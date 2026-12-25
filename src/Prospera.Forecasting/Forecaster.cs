using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting;

/// <summary>
/// Plays a plan day by day. Each day runs in ten steps, always in the same order. A payment is made even when its account lacks
/// the money; the close of the day reports it.
/// </summary>
public static class Forecaster
{
    /// <summary>Runs a plan. The same plan always gives the same result.</summary>
    /// <exception cref="ArgumentException">The plan contradicts itself, such as a flow into an account it doesn't have.</exception>
    public static ForecastResult Run(Plan plan)
    {
        var day = new DayContext(plan);
        Check(plan, day);

        var flows = plan.Flows.Select(f => new DueFlow(f, plan)).ToList();
        var incomes = flows.Where(f => f.Flow.Kind == FlowKind.Income).ToList();
        var transfers = flows.Where(f => f.Flow.Kind == FlowKind.Transfer).ToList();
        var bills = flows.Where(f => f.Flow.Kind == FlowKind.Bill).ToList();
        var spending = plan.Spending.Select(line => (Line: line, Weekly: new Indexed(line.WeeklyCents, line.Index, 0, line.AmountAsAt, plan))).ToList();
        var behaving = plan.Accounts
            .Select(account => (Account: account, Behaviour: Behaviours.Behaviours.All.FirstOrDefault(b => b.Handles(account))!))
            .Where(pair => pair.Behaviour is not null).ToList();
        var shortfalls = plan.Accounts.Where(a => a.Type is AccountType.Cash or AccountType.Offset or AccountType.Savings)
            .Select(a => new Shortfall(a)).ToList();

        for (var number = plan.Start.DayNumber; number <= plan.End.DayNumber; number++)
        {
            day.Date = DateOnly.FromDayNumber(number);
            if (day.Date is { Month: 7, Day: 1 } && day.Date > plan.Start)
            {
                foreach (var flow in flows) flow.Amount.Step(day.Date);
                foreach (var (_, weekly) in spending) weekly.Step(day.Date);
            }

            // 1. Rates.
            foreach (var (account, behaviour) in behaving) behaviour.StartOfDay(day, account);

            // 2. Money in.
            foreach (var flow in incomes)
            {
                if (flow.IsDue(day.Date)) Post(day, flow, EventKind.IncomeIn, flow.Flow.Account, 1);
            }

            foreach (var (account, behaviour) in behaving) behaviour.MoneyIn(day, account);

            // 4. Transfers, in the plan's order.
            foreach (var flow in transfers)
            {
                if (!flow.IsDue(day.Date)) continue;
                Post(day, flow, EventKind.TransferOut, flow.Flow.Account, -1);
                Post(day, flow, EventKind.TransferIn, flow.Flow.ToAccount!.Value, 1);
            }

            // 5. Loans.
            foreach (var (account, behaviour) in behaving) behaviour.LoanStep(day, account);

            // 6. Money out.
            foreach (var flow in bills)
            {
                if (flow.IsDue(day.Date)) Post(day, flow, EventKind.BillOut, flow.Flow.Account, -1);
            }

            foreach (var (line, weekly) in spending)
            {
                if (day.Date >= (line.From ?? plan.Start) && day.Date <= (line.To ?? plan.End))
                    day.Post(EventKind.Spending, line.Account, -DayPart(weekly.Cents, day.Date), SourceKind.Spending, line.Id, line.ChangeId, line.Name);
            }

            // 7. Cards.
            foreach (var (account, behaviour) in behaving) behaviour.CardStep(day, account);

            // 9. Close.
            foreach (var (account, behaviour) in behaving) behaviour.Close(day, account);

            // 10. Check.
            foreach (var shortfall in shortfalls) shortfall.Check(day);
        }

        foreach (var shortfall in shortfalls) shortfall.End(day);
        return new(plan, day.Events, [], day.Warnings);
    }

    /// <summary>A day's part of a weekly amount. The seven parts, from Monday, always add up to the week.</summary>
    private static long DayPart(long weeklyCents, DateOnly date)
    {
        var index = ((int)date.DayOfWeek + 6) % 7;
        return weeklyCents * (index + 1) / 7 - weeklyCents * index / 7;
    }

    private static void Post(DayContext day, DueFlow due, EventKind kind, Guid account, int sign) =>
        day.Post(kind, account, sign * due.Amount.Cents, SourceKind.Flow, due.Flow.Id, due.Flow.ChangeId, due.Flow.Name);

    private static void Check(Plan plan, DayContext day)
    {
        if (plan.End < plan.Start) throw new ArgumentException("The forecast ends before it starts.", nameof(plan));

        foreach (var flow in plan.Flows)
        {
            Need(flow.Account, flow.Name);
            if (flow.Kind == FlowKind.Transfer) Need(flow.ToAccount, flow.Name);
            NotNegative(flow.AmountCents, flow.Name);
        }

        foreach (var line in plan.Spending)
        {
            Need(line.Account, line.Name);
            NotNegative(line.WeeklyCents, line.Name);
        }

        foreach (var account in plan.Accounts)
        {
            foreach (var other in account.Terms?.MovesMoneyWith ?? []) Need(other, account.Name);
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

    /// <summary>An amount that steps on each 1 July after the date it is as at.</summary>
    private sealed class Indexed
    {
        private readonly int _rateBp;
        private readonly DateOnly _asAt;

        public Indexed(long cents, Indexation index, int ownRateBp, DateOnly? asAt, Plan plan)
        {
            Cents = cents;
            _asAt = asAt ?? plan.Start;
            _rateBp = index switch
            {
                Indexation.Inflation => plan.Assumptions.InflationBp,
                Indexation.Wages => plan.Assumptions.WageGrowthBp,
                Indexation.Own => ownRateBp,
                _ => 0,
            };

            // Those before the run have already happened.
            for (var year = _asAt.Year; year <= plan.Start.Year; year++)
            {
                if (new DateOnly(year, 7, 1) <= plan.Start) Step(new(year, 7, 1));
            }
        }

        public long Cents { get; private set; }

        public void Step(DateOnly firstOfJuly)
        {
            if (firstOfJuly > _asAt) Cents = Rates.Index(Cents, _rateBp);
        }
    }

    /// <summary>The dates of a schedule within the run, taken one at a time as the days pass.</summary>
    private sealed class DueDates(Schedule schedule, Plan plan)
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

    private sealed class DueFlow(Flow flow, Plan plan)
    {
        private readonly DueDates _dates = new(flow.Schedule, plan);

        public Flow Flow => flow;

        public Indexed Amount { get; } = new(flow.AmountCents, flow.Index, flow.OwnRateBp, flow.AmountAsAt, plan);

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
