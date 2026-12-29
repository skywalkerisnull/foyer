using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting;

/// <summary>
/// Plays a plan day by day. Each day runs in ten steps, always in the same order. A payment is made even when its account lacks
/// the money; the close of the day reports it.
/// </summary>
public static class Forecaster
{
    /// <summary>Runs a plan. The same plan always gives the same result.</summary>
    /// <exception cref="ArgumentException">
    /// The plan contradicts itself, such as a flow into an account it doesn't have, or its amounts grow past what can be counted.
    /// </exception>
    public static ForecastResult Run(Plan plan)
    {
        try
        {
            return Play(plan);
        }
        catch (OverflowException e)
        {
            throw new ArgumentException("The plan's amounts or rates are too large to forecast.", nameof(plan), e);
        }
    }

    private static ForecastResult Play(Plan plan)
    {
        var day = new DayContext(plan);
        Check(plan, day);

        var pays = plan.Pays.Select(p => new DuePay(p, plan)).ToList();
        var paidToday = new List<(Pay Pay, Payslip Slip)>();
        var flows = plan.Flows.Select(f => new DueFlow(f, plan)).ToList();
        var incomes = flows.Where(f => f.Flow.Kind == FlowKind.Income).ToList();
        var transfers = flows.Where(f => f.Flow.Kind == FlowKind.Transfer).ToList();
        var bills = flows.Where(f => f.Flow.Kind == FlowKind.Bill).ToList();
        var firsts = plan.Spending.Select(line => line.Id).Distinct().ToDictionary(id => id, _ => new FirstDay());
        var spending = plan.Spending.Select(line => new DueSpending(line, plan, flows) { First = firsts[line.Id] }).ToList();
        var debts = plan.Accounts.Where(a => a.Type is AccountType.Loan or AccountType.OtherDebt).ToDictionary(a => a.Id);
        var (paidOff, done) = (new HashSet<Guid>(), new HashSet<Guid>());
        var paying = plan.Flows.Select(f => f.Debt).OfType<Guid>().Distinct().ToList();
        var weekly = new Dictionary<Guid, WeeklySpending>();
        var behaving = plan.Accounts
            .Select(account => (Account: account, Behaviour: Behaviours.Behaviours.All.FirstOrDefault(b => b.Handles(account))!))
            .Where(pair => pair.Behaviour is not null).ToList();
        var paidFromSpending = plan.Spending.SelectMany(l => l.Repays?.Accounts ?? []).ToHashSet();
        var repaying = behaving.Where(b => paidFromSpending.Contains(b.Account.Id)).ToList();
        // A card paid in full has nothing to pay in a month without purchases, but isn't done with.
        var clearable = repaying.Where(r => r.Account.Terms is not CardTerms { PaidInFull: true }).Select(r => r.Account).ToList();
        var (repaid, before) = (new Dictionary<Guid, long>(), new Dictionary<Guid, long>());
        var (cleared, passed) = (new HashSet<Guid>(), new HashSet<(Guid, Guid?)>());
        var shortfalls = plan.Accounts.Where(a => a.Type.HoldsCash())
            .Select(a => new Shortfall(a)).ToList();

        day.Tax.SayIfLastYearIsDue(day);
        EstimateTax();
        for (var number = plan.Start.DayNumber; number <= plan.End.DayNumber; number++)
        {
            day.Date = DateOnly.FromDayNumber(number);
            if (plan.Assumptions.Rises.Is(day.Date) && day.Date > plan.Start)
            {
                foreach (var pay in pays) pay.Step(day.Date);
                foreach (var flow in flows) flow.Amount.Step(day.Date);
                foreach (var line in spending) line.Weekly.Step(day.Date);
            }

            // Debts that owed nothing when the day began. The day one is cleared still has its last payment.
            foreach (var debt in paying)
            {
                if (Owes(debt) == 0) done.Add(debt);
            }

            // 1. Rates.
            foreach (var (account, behaviour) in behaving) behaviour.StartOfDay(day, account);

            // 2. Money in.
            paidToday.Clear();
            foreach (var due in pays)
            {
                if (!due.IsDue(day.Date)) continue;
                var (pay, slip) = (due.Pay, PayMaths.Slip(due.Pay, due.Gross.Cents, due.Net?.Cents, day.Tax.Table, Besides(pays, due, day.Date)));
                day.Post(EventKind.PayIn, pay.Account, slip.NetCents, SourceKind.Pay, pay.Id, pay.ChangeId, pay.Name);
                paidToday.Add((pay, slip));
            }

            foreach (var flow in incomes)
            {
                if (!flow.IsDue(day.Date)) continue;
                if (flow.Flow.Debt is { } brought)
                {
                    // Its last payment is only what is left.
                    day.Post(EventKind.IncomeIn, flow.Flow.Account, Math.Min(flow.Amount.Cents, Owes(brought)), SourceKind.Flow, flow.Flow.Id, flow.Flow.ChangeId, flow.Flow.Name);
                    continue;
                }

                Post(day, flow, EventKind.IncomeIn, flow.Flow.Account, 1);
                day.Tax.Flow(day, flow.Flow, flow.Signed);
            }

            foreach (var (account, behaviour) in behaving) behaviour.MoneyIn(day, account);
            day.Tax.Settle(day, EventKind.TaxRefund);

            // 3. Super.
            foreach (var (pay, slip) in paidToday) Contribute(day, pay, slip);

            // 4. Transfers, in the plan's order.
            foreach (var flow in transfers)
            {
                if (!flow.IsDue(day.Date) || (flow.Flow.Debt is { } owing && done.Contains(owing))) continue;
                var cents = Taken(flow);
                Move(EventKind.TransferOut, flow.Flow.Account, -cents);
                Move(EventKind.TransferIn, flow.Flow.ToAccount!.Value, cents);

                void Move(EventKind kind, Guid account, long amount) => day.Post(kind, account, amount, SourceKind.Flow, flow.Flow.Id, flow.Flow.ChangeId, flow.Flow.Name);
            }

            // 5. Loans.
            foreach (var (account, behaviour) in behaving) behaviour.LoanStep(day, account);

            // 6. Money out.
            foreach (var flow in bills)
            {
                if (!flow.IsDue(day.Date) || (flow.Flow.Debt is { } debt && done.Contains(debt))) continue;
                Post(day, flow, EventKind.BillOut, flow.Flow.Account, -1);
                day.Tax.Flow(day, flow.Flow, flow.Signed);
            }

            repaid.Clear();
            foreach (var account in repaying) repaid[account.Account.Id] = account.Behaviour.RepaidWeekly(day, account.Account);
            Free();
            foreach (var due in spending)
            {
                due.Decide(day.Date, repaid);
                var line = due.Line;
                if (!due.Runs(day.Date)) continue;
                if (due.PassedBy(day.Date, repaid) is var (needed, amount) && passed.Add((line.Id, line.ChangeId))) day.Warn(WarningKind.BillsPassAmount, day.Date, line.Account, needed, line.Name, amount);
                var left = due.Left(day.Date, repaid);
                if ((due.First.On ??= day.Date) == day.Date) Count(line, left);
                var part = DayPart(due.InMonth(left, day.Date), day.Date);
                day.Post(line.ToAccount is null ? EventKind.Spending : EventKind.TransferOut, line.Account, -part, SourceKind.Spending, line.Id, line.ChangeId, line.Name, line.ToAccount);
                if (line.ToAccount is { } into) day.Post(EventKind.TransferIn, into, part, SourceKind.Spending, line.Id, line.ChangeId, line.Name, line.Account);
            }

            // 7. Cards.
            foreach (var (account, behaviour) in behaving) behaviour.CardStep(day, account);

            // 8. Tax bill.
            day.Tax.Settle(day, EventKind.TaxBill);

            // 9. Close.
            foreach (var (account, behaviour) in behaving) behaviour.Close(day, account);
            day.Tax.Close(day);

            // 10. Check.
            foreach (var shortfall in shortfalls) shortfall.Check(day);
        }

        foreach (var shortfall in shortfalls) shortfall.End(day);
        day.Tax.SayCapsPassed(day);
        return new(plan, day.Events, day.Tax.Years, day.Warnings) { Spending = [.. weekly.Values] };

        // What came before the start is as the records have it, whatever a scenario changes from then on.
        void EstimateTax()
        {
            var records = plan.Records;
            var (earned, moved) = records is null ? (pays, flows) : ([.. records.Pays.Select(p => new DuePay(p, records))], [.. records.Flows.Select(f => new DueFlow(f, records))]);
            day.Tax.Estimate(day, earned.Select(p => (p.Pay, p.Gross.Cents, p.Net?.Cents)), moved.Select(f => (f.Flow, f.Signed)));
        }

        long Owes(Guid account) => Math.Max(0, -day.Balance(account));

        // A debt takes no more than is owed. The rest stays where it is, which is said the first time.
        long Taken(DueFlow flow)
        {
            var cents = flow.Amount.Cents;
            if (!debts.TryGetValue(flow.Flow.ToAccount!.Value, out var debt)) return cents;
            var behaviour = behaving.FirstOrDefault(b => b.Account.Id == debt.Id).Behaviour;
            var taken = behaviour?.Takes(day, debt, cents) ?? Math.Min(cents, Owes(debt.Id));
            var cleared = taken > 0 ? day.Date : day.Events.LastOrDefault(e => e.AccountId == debt.Id)?.Date ?? (debt.OpeningCents < 0 ? plan.Start : null);
            if (taken < cents && cleared is { } on && paidOff.Add(debt.Id)) day.Warn(WarningKind.LoanPaidOff, on, debt.Id, cents - taken, debt.Name);
            return taken;
        }

        void Count(SpendingLine line, long left)
        {
            var bills = (line.Kept?.BillsWeekly ?? 0) + (line.Repays?.Accounts.Sum(a => repaid.GetValueOrDefault(a)) ?? 0);
            var into = line.ToAccount is null ? 0 : left;
            weekly[line.Id] = weekly.TryGetValue(line.Id, out var had)
                ? had with { WeeklyCents = had.WeeklyCents + left, IntoAccountsCents = had.IntoAccountsCents + into, WholeCents = had.WholeCents + left }
                : new(line.Id, line.Name, left, into, left + bills);
        }

        // Says once for each envelope what it no longer needs when a loan or card it pays is cleared.
        void Free()
        {
            foreach (var account in clearable)
            {
                var now = repaid[account.Id];
                if (now == 0 && before.GetValueOrDefault(account.Id) is > 0 and var was && cleared.Add(account.Id))
                {
                    foreach (var envelope in spending.Where(s => s.Runs(day.Date) && s.Line.Repays?.Accounts.Contains(account.Id) == true).GroupBy(s => s.Line.Id))
                    {
                        day.Warn(WarningKind.EnvelopeFreed, day.Date, account.Id, envelope.Sum(s => s.Freed(was, repaid)), envelope.First().Line.Name);
                    }
                }

                before[account.Id] = now;
            }
        }
    }

    /// <summary>For a pay that comes once: what the person's regular pays in force that day come to in a year, less what is sacrificed.</summary>
    private static long Besides(List<DuePay> pays, DuePay once, DateOnly date)
    {
        if (once.Pay.Schedule.Frequency != Frequency.Once) return 0;
        return pays.Where(p => p.Pay.PersonId == once.Pay.PersonId && InForce(p.Pay.Schedule)).DistinctBy(p => p.Pay.Id)
            .Sum(p => Rates.Portion(p.Gross.Cents - p.Pay.SacrificePerPayCents * p.Pay.Schedule.PerYear, p.Pay.PercentOfPayBp, 10_000));

        // One whose next pay is no more than a period away.
        bool InForce(Schedule schedule) => schedule.PerYear > 0 && schedule.NextAfter(date.AddDays(-1)) is { } next && next.DayNumber - date.DayNumber <= 366 / schedule.PerYear;
    }

    /// <summary>A day's part of a weekly amount. The seven parts, from Monday, always add up to the week.</summary>
    private static long DayPart(long weeklyCents, DateOnly date)
    {
        var index = ((int)date.DayOfWeek + 6) % 7;
        return weeklyCents * (index + 1) / 7 - weeklyCents * index / 7;
    }

    private static void Post(DayContext day, DueFlow due, EventKind kind, Guid account, int sign) =>
        day.Post(kind, account, sign * due.Amount.Cents, SourceKind.Flow, due.Flow.Id, due.Flow.ChangeId, due.Flow.Name);

    /// <summary>The employer's contribution and what was sacrificed go to super, then the fund's tax on both comes out.</summary>
    private static void Contribute(DayContext day, Pay pay, Payslip slip)
    {
        var guarantee = day.Tax.Pay(day, pay, slip);
        if (pay.SuperAccount is not { } super) return;
        var tax = Rates.Portion(guarantee + slip.SacrificeCents, day.Tax.Table.ContributionsTaxBp.Value, 10_000);
        day.Post(EventKind.SuperContribution, super, guarantee, SourceKind.Pay, pay.Id, pay.ChangeId, pay.Name);
        day.Post(EventKind.SuperContribution, super, slip.SacrificeCents, SourceKind.Pay, pay.Id, pay.ChangeId, $"{pay.Name}: salary sacrifice");
        day.Post(EventKind.ContributionsTax, super, -tax, SourceKind.Pay, pay.Id, pay.ChangeId, pay.Name);
    }

    private static void Check(Plan plan, DayContext day)
    {
        if (plan.End < plan.Start) throw new ArgumentException("The forecast ends before it starts.", nameof(plan));
        // A pay's own figures would show in what it puts into super, and in an estimated pay after tax.
        if (plan.WithoutTax && plan.Pays.Count > 0) throw new ArgumentException("A plan without tax has no pays, only income.", nameof(plan));

        foreach (var flow in plan.Flows)
        {
            Need(flow.Account, flow.Name);
            if (flow.Kind == FlowKind.Transfer) Need(flow.ToAccount, flow.Name);
            NotNegative(flow.AmountCents, flow.Name);
            if (flow.Tax is FlowTax.RentalIncome or FlowTax.RentalCost && plan.Rentals.All(r => r.Id != flow.RentalId))
                throw new ArgumentException($"'{flow.Name}' is for a rental that is not in the plan.", nameof(plan));
        }

        foreach (var pay in plan.Pays)
        {
            Need(pay.Account, pay.Name);
            if (pay.SuperAccount is { } super) Need(super, pay.Name);
            if (plan.People.All(p => p.Id != pay.PersonId)) throw new ArgumentException($"'{pay.Name}' is paid to someone who is not in the plan.", nameof(plan));
            NotNegative(Math.Min(Math.Min(pay.GrossYearlyCents, pay.SacrificePerPayCents), Math.Min(pay.NetPerPayCents ?? 0, pay.PercentOfPayBp)), pay.Name);
        }

        foreach (var rental in plan.Rentals) Need(rental.PropertyAccount, "A rental");

        foreach (var line in plan.Spending)
        {
            Need(line.Account, line.Name);
            if (line.ToAccount is { } into) Need(into, line.Name);
            NotNegative(line.WeeklyCents, line.Name);
            foreach (var repaid in line.Repays?.Accounts ?? []) Need(repaid, line.Name);
        }

        foreach (var account in plan.Accounts)
        {
            foreach (var other in account.Terms?.MovesMoneyWith ?? []) Need(other, account.Name);
        }

        // An offset account's money can save interest on one loan only, on any night.
        var offsetFor = new Dictionary<Guid, List<(PlanAccount Loan, IReadOnlyList<DaySpan> Days)>>();
        foreach (var loan in plan.Accounts)
        {
            if (loan.Terms is not LoanTerms terms) continue;
            foreach (var offset in terms.Offsets)
            {
                if (!offsetFor.TryGetValue(offset, out var held)) offsetFor[offset] = held = [];
                IReadOnlyList<DaySpan> days = [.. terms.DaysOf(offset)];
                var name = plan.Accounts.FirstOrDefault(a => a.Id == offset)?.Name ?? "An account";
                if (held.Exists(h => h.Loan == loan)) throw new ArgumentException($"'{name}' is listed twice as an offset account of '{loan.Name}'.", nameof(plan));
                if (held.Find(h => h.Days.Any(d => days.Any(d.Overlaps))) is { Loan: { } other })
                    throw new ArgumentException($"'{name}' is an offset account of both '{other.Name}' and '{loan.Name}'. It can only be one loan's.", nameof(plan));
                held.Add((loan, days));
            }
        }

        void Need(Guid? account, string name)
        {
            if (account is not { } id || !day.Has(id)) throw new ArgumentException($"'{name}' uses an account that is not in the plan.", nameof(plan));
        }

        void NotNegative(long cents, string name)
        {
            if (cents < 0) throw new ArgumentException($"'{name}' has a negative amount.", nameof(plan));
        }
    }

    /// <summary>The dates of a schedule within the run, taken one at a time as the days pass.</summary>
    internal sealed class DueDates(Schedule schedule, Plan plan)
    {
        private readonly IEnumerator<DateOnly> _dates = schedule.Between(plan.Start, plan.End).GetEnumerator();
        private DateOnly? _next;
        private bool _started;

        /// <summary>Whether today is one. Asked once a day, in order.</summary>
        public bool IsDue(DateOnly date)
        {
            if (!_started) (_started, _next) = (true, Next());
            if (_next != date) return false;
            _next = Next();
            return true;
        }

        private DateOnly? Next() => _dates.MoveNext() ? _dates.Current : null;
    }

    internal sealed class DueFlow(Flow flow, Plan plan)
    {
        private readonly DueDates _dates = new(flow.Schedule, plan);

        public Flow Flow => flow;

        public Indexed Amount { get; } = new(flow.AmountCents, flow.Index, flow.OwnRateBp, flow.AmountAsAt, plan);

        /// <summary>The amount as it changes the account's balance.</summary>
        public long Signed => flow.Kind == FlowKind.Income ? Amount.Cents : -Amount.Cents;

        public bool IsDue(DateOnly date) => _dates.IsDue(date);
    }

    /// <summary>A pay, whose yearly gross and entered pay after tax both step with wages.</summary>
    private sealed class DuePay(Pay pay, Plan plan)
    {
        private readonly DueDates _dates = new(pay.Schedule, plan);

        public Pay Pay => pay;

        public Indexed Gross { get; } = new(pay.GrossYearlyCents, Indexation.Wages, 0, pay.AmountAsAt, plan);

        public Indexed? Net { get; } = pay.NetPerPayCents is { } net ? new(net, Indexation.Wages, 0, pay.AmountAsAt, plan) : null;

        public void Step(DateOnly day)
        {
            Gross.Step(day);
            Net?.Step(day);
        }

        public bool IsDue(DateOnly date) => _dates.IsDue(date);
    }

    /// <summary>The days an account closes below zero: one warning for each unbroken run of them, with the lowest balance.</summary>
    private sealed class Shortfall(PlanAccount account)
    {
        private DateOnly? _since;
        private long _lowest;

        public void Check(DayContext day)
        {
            var balance = day.Balance(account.Id);
            if (balance >= 0) End(day);
            else (_since, _lowest) = (_since ?? day.Date, Math.Min(_lowest, balance));
        }

        public void End(DayContext day)
        {
            if (_since is { } since) day.Warn(WarningKind.Shortfall, since, account.Id, _lowest, account.Name);
            (_since, _lowest) = (null, 0);
        }
    }
}
