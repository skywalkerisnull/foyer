using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Budgets;

/// <summary>What is still to come in a budget: its recurring items, and what they leave safe to spend.</summary>
public sealed partial class BudgetGrpcService
{
    /// <summary>An occurrence as a budget counts it, its amounts from the side of the budget's accounts.</summary>
    /// <param name="State">What became of it as far as this budget's accounts have shown.</param>
    /// <param name="OtherHasIt">Whether only the account at the other end has shown it.</param>
    /// <param name="PaidBy">The transaction on this budget's account that paid it.</param>
    private sealed record Due(RecurringItemEntity Item, DateOnly Date, OccurrenceState State, Counted Counted, long Cents, long? ActualCents, bool OtherHasIt, Guid? PaidBy = null, Guid? OtherBudget = null)
    {
        /// <summary>How much of it pays back what is owed now, which the cash is given without, or with, already.</summary>
        public long PaysBackCents { get; init; }

        /// <summary>What it changes what can be spent by.</summary>
        public long CountedCents => Cents - Math.Sign(Cents) * PaysBackCents;

        /// <summary>Whether it is still to happen here: due, or late.</summary>
        public bool IsOwing => State is OccurrenceState.Due or OccurrenceState.Late;

        /// <summary>Money in that can't be counted until it arrives: it is late, or was sent and isn't here yet.</summary>
        public bool IsAwaited => IsOwing && Cents > 0 && (OtherHasIt || State == OccurrenceState.Late);

        /// <summary>
        /// The day it counts from in what the accounts would hold. What is late counts today. Money in that is due today and isn't
        /// here yet counts from tomorrow, so that today's figure never offers it.
        /// </summary>
        public DateOnly CountedOn(DateOnly today) => Cents > 0 && Date <= today ? today.AddDays(1) : Date < today ? today : Date;

        /// <summary>Whether it is money out of the budgets altogether: a bill, or a transfer to an account outside them.</summary>
        public bool IsBill => Cents < 0 && Counted.Kind is LineKind.Envelope or LineKind.NoEnvelope or LineKind.Unsorted;
    }

    /// <summary>What was read about the days around today, and what came of it.</summary>
    /// <param name="SetAside">What each set aside envelope has for its unpaid bills, and those bills. One still to start has nothing yet.</param>
    private sealed record Outlook(
        IReadOnlyList<Due> Dues, Contracts.V1.SafeToSpend Safe, IReadOnlyDictionary<Guid, (EnvelopeShortfall? Shortfall, IReadOnlyList<Due> Next)> Bills,
        IReadOnlyDictionary<Guid, (long LeftCents, IReadOnlyList<Due> Bills)> SetAside);

    public override async Task<GetSafeToSpendResponse> GetSafeToSpend(GetSafeToSpendRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("budget_id", request.BudgetId);
        var today = clock.Today();
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var scheme = await SchemeAsync(id, ct);
        var totals = await lines.TotalsAsync(scheme, [BudgetCalendar.WeekStart(today)], today, ct);
        var outlook = await OutlookAsync(scheme, totals, await MovesAsync(scheme, ct), today, ct);
        await WarnAsync(outlook.Safe, scheme, ct);
        await moment.CommitAsync(ct);
        return new() { SafeToSpend = outlook.Safe };
    }

    /// <summary>A budget's occurrences between two dates, whatever became of them, leaving out money that stays inside it.</summary>
    private async Task<IReadOnlyList<Due>> DuesAsync(BudgetScheme scheme, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var dues = new List<Due>();
        foreach (var (item, occurrence) in await occurrences.BetweenAsync(from, to, ct))
        {
            if (scheme.OfItem(item, occurrence.Due) is not var (counted, cents)) continue;
            // Each budget goes by what its own accounts have shown, so that neither counts money it doesn't have.
            var own = scheme.SeesOwnAccount(item);
            var elsewhere = occurrence.State == OccurrenceState.Paid && !(own ? occurrence.InAccount : occurrence.Other is not null);
            var state = elsewhere ? OccurrenceMatcher.Unpaid(occurrence.Due, clock.Today()) : occurrence.State;
            dues.Add(new(item, occurrence.Due, state, counted, cents, elsewhere ? null : own ? occurrence.ActualCents : occurrence.Other?.AmountCents, elsewhere,
                elsewhere || state != OccurrenceState.Paid ? null : own ? occurrence.TransactionId : occurrence.Other?.Id, scheme.OtherBudgetOf(item)));
        }

        return dues;
    }

    /// <param name="totals">The budget's totals up to today, apart from the start of this week on.</param>
    /// <param name="from">The first day whose occurrences are wanted; earlier ones are read as well when they may be late.</param>
    private async Task<Outlook> OutlookAsync(BudgetScheme scheme, IReadOnlyList<BudgetTotal> totals, IReadOnlyList<EnvelopeMoveEntity> moves, DateOnly from, CancellationToken ct)
    {
        var today = clock.Today();
        var (week, lateFrom, last) = (BudgetCalendar.WeekStart(today), today.AddDays(-OccurrenceMatcher.LateDays), today.AddDays(SafeToSpend.WindowDays - 1));
        // A bill paid by a transaction without a category isn't in its envelope's figures yet, however long ago it was.
        var unsorted = scheme.Envelopes.Any(e => e.Kind == EnvelopeKind.SetAside) && totals.Any(t => t.Kind == LineKind.Unsorted) ? await lines.UnsortedAsync(scheme, today, ct) : [];
        var paidFrom = unsorted.Count > 0 ? unsorted.Values.Min().AddDays(-OccurrenceMatcher.LateDays) : lateFrom;
        var dues = await DuesAsync(scheme, new[] { from, lateFrom, paidFrom }.Min(), today.AddYears(1), ct);
        var paidUnsorted = dues.Where(d => d.PaidBy is { } id && unsorted.ContainsKey(id))
            .Select(d => (scheme.OfItem(d.Item, d.Date, unsorted[d.PaidBy!.Value])?.Counted.EnvelopeId, Cents: -d.ActualCents ?? 0))
            .Where(p => p.EnvelopeId is not null).ToLookup(p => p.EnvelopeId!.Value, p => p.Cents);
        var between = await OwedAsync(scheme, today, ct);
        // A payment that pays back what is owed isn't taken off again, in the order they are due.
        var unpaid = between.ToDictionary(o => o.BudgetId, o => o.Cents);
        var owing = dues.Where(d => d.IsOwing && !d.IsAwaited).OrderBy(d => d.Date).Select(d =>
        {
            if (d.OtherBudget is not { } other || unpaid.GetValueOrDefault(other) is var owed && Math.Sign(owed) != Math.Sign(d.Cents)) return d;
            var back = Math.Min(Math.Abs(owed), Math.Abs(d.Cents));
            unpaid[other] = owed - Math.Sign(owed) * back;
            return d with { PaysBackCents = back };
        }).ToList();
        var awaited = dues.Where(d => d.IsAwaited).ToList();
        var scheduled = owing.Where(d => d.Date <= last).ToList();
        var envelopes = scheme.Envelopes.Where(e => !(e.ArchivedFrom <= today)).Select(e =>
        {
            var input = Input(e, scheme, totals, moves);
            var bills = owing.Where(d => d.Cents < 0 && d.Counted.EnvelopeId == e.Id).ToList();
            var left = input.StartWeek <= today ? EnvelopeLedger.Figures(input, week, week.AddDays(6), today).LeftCents : 0;
            if (e.Kind == EnvelopeKind.SetAside) left -= paidUnsorted[e.Id].Sum();
            return (Envelope: e, Input: input, Started: input.StartWeek <= today, Left: left, Bills: bills, InWindow: -bills.Where(d => d.Date <= last).Sum(d => d.Cents));
        }).ToList();
        var (spending, setAside) = (envelopes.Where(e => e.Envelope.Kind == EnvelopeKind.Spending).ToList(), envelopes.Where(e => e.Envelope.Kind == EnvelopeKind.SetAside).ToList());

        var ours = scheme.AccountIds;
        var cash = await balances.DetailAsync(db.Accounts.AsNoTracking().Where(a => ours.Contains(a.Id)), today, ct);
        var pay = owing.Where(d => d.Cents > 0 && d.Item.Kind is RecurringKind.Income or RecurringKind.Transfer).Min(d => (DateOnly?)d.CountedOn(today));
        var reservedFrom = SafeToSpend.ReservedFrom(today, pay);
        var spends = spending.Select(e => e.Envelope.Id).ToHashSet();
        var result = SafeToSpend.Calculate(
            cash.Values.Sum(b => b.Cents) + between.Sum(o => o.Cents), today, pay, [.. scheduled.Where(d => !IsSpending(d)).Select(d => (d.CountedOn(today), d.CountedCents))],
            [.. spending.Select(e => new SpendingReserve((from, to) => EnvelopeLedger.BudgetBetween(e.Input, from, to), [.. e.Bills.Select(b => (b.Date, -b.Cents))]))],
            [.. setAside.Select(e => (e.Left, e.InWindow))]);
        var basis = result.NextPay is not null ? SafeToSpendBasis.NextPay
            : scheduled.Count + awaited.Count + envelopes.Count > 0 ? SafeToSpendBasis.NoPay : SafeToSpendBasis.NothingSetUp;
        return new(dues, new Contracts.V1.SafeToSpend
        {
            SafeCents = basis == SafeToSpendBasis.NothingSetUp ? 0 : result.SafeCents,
            Basis = basis,
            AsAt = today.ToProto(),
            NextPay = result.NextPay.ToProto(),
            NextPayKnown = result.NextPay is not null,
            ReservedFrom = result.ReservedFrom.ToProto(),
            CashCents = cash.Values.Sum(b => b.Cents),
            OwedCents = between.Sum(o => o.Cents),
            Owed = { between.Select(o => new OwedAmount { BudgetId = o.BudgetId.ToString(), Cents = o.Cents }) },
            Accounts = { cash.OrderBy(b => b.Key).Select(b => new AccountCash { AccountId = b.Key.ToString(), BalanceCents = b.Value.Cents }) },
            LowPointCents = result.LowPointCents,
            LowPointOn = result.LowPointOn.ToProto(),
            HeldCents = result.HeldCents,
            Held =
            {
                setAside.Where(e => e.Left > e.InWindow && e.Left > 0).Select(e => new HeldEnvelope
                {
                    EnvelopeId = e.Envelope.Id.ToString(), Name = e.Envelope.Name, LeftCents = e.Left, DueCents = e.InWindow, HeldCents = e.Left - e.InWindow,
                }),
            },
            Days = { result.Days.Select(d => new CashDay { Date = d.Date.ToProto(), Cents = d.Cents }) },
            Scheduled =
            {
                scheduled.Select(d =>
                {
                    var message = ToMessage(d, IsSpending(d) && d.Date >= reservedFrom);
                    message.CountedOn = d.CountedOn(today).ToProto();
                    return message;
                }),
            },
            Awaited = { awaited.Select(d => ToMessage(d)) },
            LeftInEnvelopesCents = spending.Sum(e => Math.Max(0, e.Left)),
        }, setAside.Where(e => e.Started).ToDictionary(e => e.Envelope.Id, e => (ToShortfall(e.Left, e.Input, e.Bills), Next(e.Bills))),
            setAside.ToDictionary(e => e.Envelope.Id, e => (e.Left, (IReadOnlyList<Due>)e.Bills)));

        bool IsSpending(Due due) => due.Cents < 0 && due.Counted.EnvelopeId is { } id && spends.Contains(id);

        EnvelopeShortfall? ToShortfall(long left, EnvelopeInput input, List<Due> bills) =>
            EnvelopeLedger.Shortfall(left, monday => EnvelopeLedger.WeeklyOn(input, monday), today, [.. bills.Select(b => (b.Date, -b.Cents))]) is var (cents, due)
                ? new() { Cents = cents, Bill = ToMessage(bills.Where(b => b.Date == due).MinBy(b => b.Cents)!) } : null;

        IReadOnlyList<Due> Next(List<Due> bills) => bills.Exists(b => b.Date <= last) ? [.. bills.Where(b => b.Date <= last)] : [.. bills.Take(1)];
    }

    /// <summary>What each other budget owes this one at the end of a day, negative when this one owes it; those with nothing left out.</summary>
    private async Task<IReadOnlyList<(Guid BudgetId, long Cents)>> OwedAsync(BudgetScheme scheme, DateOnly on, CancellationToken ct)
    {
        if (!scheme.Sharing.IsOn) return [];
        var owing = await lines.OwingAsync(scheme, on, ct);
        return [.. scheme.Sharing.Starts.Keys.Where(id => id != scheme.Budget.Id).OrderBy(id => id).Select(id => (id, owing.Owes(id, scheme.Budget.Id, on))).Where(o => o.Item2 != 0)];
    }

    /// <summary>What the recurring items that go on, and this week's envelope amounts, come to a week.</summary>
    private WeeklyPlan WeeklyPlanOf(BudgetScheme scheme, IReadOnlyList<RecurringItemEntity> items)
    {
        var today = clock.Today();
        var plan = new WeeklyPlan { EnvelopesCents = scheme.Envelopes.Sum(e => EnvelopeLedger.WeeklyOn(Input(e, scheme, [], []), today)) };
        foreach (var item in items)
        {
            var schedule = item.Schedule;
            if (schedule.NextAfter(today.AddDays(-1)) is not { } next || scheme.OfItem(item, next) is not var (counted, cents)) continue;
            var weekly = cents > 0 ? BudgetCalendar.WeeklyEquivalent(cents, schedule.PerYear, moneyOut: false) : -BudgetCalendar.WeeklyEquivalent(-cents, schedule.PerYear, moneyOut: true);
            if (counted.Kind == LineKind.Income) plan.IncomeCents += weekly;
            else if (counted.Kind == LineKind.ContributionIn) plan.ContributionsInCents += weekly;
            else if (counted.Kind == LineKind.ContributionOut) plan.ContributionsOutCents -= weekly;
        }

        plan.NotGivenAJobCents = plan.IncomeCents + plan.ContributionsInCents - plan.ContributionsOutCents - plan.EnvelopesCents;
        return plan;
    }

    private static EnvelopeLine WithBills(EnvelopeLine line, Outlook? outlook)
    {
        if (outlook is not null && outlook.Bills.TryGetValue(Guid.Parse(line.EnvelopeId), out var bills))
        {
            line.Shortfall = bills.Shortfall;
            line.NextBills.AddRange(bills.Next.Select(b => ToMessage(b)));
        }

        return line;
    }

    private static BudgetDue ToMessage(Due due, bool fromReserve = false) => new()
    {
        ItemId = due.Item.Id.ToString(),
        Name = due.Item.Name,
        Kind = due.Item.Kind,
        Due = due.Date.ToProto(),
        Late = due.State == OccurrenceState.Late && !due.OtherHasIt,
        AmountCents = due.Cents,
        PaysBackCents = due.PaysBackCents,
        CountsAs = due.Counted.Kind,
        EnvelopeId = due.Counted.EnvelopeId?.ToString() ?? "",
        FromReserve = fromReserve,
        OtherAccountHasIt = due.OtherHasIt,
        AccountId = Side(due, ours: true)?.ToString() ?? "",
        OtherAccountId = Side(due, ours: false)?.ToString() ?? "",
    };

    /// <summary>The budget's account, or the one at the other end. The item's own is the budget's when both see the money go the same way.</summary>
    private static Guid? Side(Due due, bool ours) =>
        due.Cents < 0 == due.Item.AmountOn(due.Date).AmountCents < 0 == ours ? due.Item.AccountId : due.Item.OtherAccountId;
}
