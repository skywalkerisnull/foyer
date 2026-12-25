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
    private sealed record Due(RecurringItemEntity Item, DateOnly Date, OccurrenceState State, bool IsOwing, Counted Counted, long Cents, long? ActualCents)
    {
        /// <summary>Whether it is money out of the budgets altogether: a bill, or a transfer to an account outside them.</summary>
        public bool IsBill => Cents < 0 && Counted.Kind is LineKind.Envelope or LineKind.NoEnvelope or LineKind.Unsorted;
    }

    /// <summary>What was read about the days around today, and what came of it.</summary>
    private sealed record Outlook(IReadOnlyList<Due> Dues, Contracts.V1.SafeToSpend Safe, IReadOnlyDictionary<Guid, (EnvelopeShortfall? Shortfall, IReadOnlyList<Due> Next)> Bills);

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
            // A transfer seen from its other end has the opposite sign.
            var actual = scheme.IsOurs(item.AccountId) ? occurrence.ActualCents : -occurrence.ActualCents;
            dues.Add(new(item, occurrence.Due, occurrence.State, occurrence.IsOwing, counted, cents, actual));
        }

        return dues;
    }

    /// <param name="totals">The budget's totals up to today, apart from the start of this week on.</param>
    /// <param name="from">The first day whose occurrences are wanted; earlier ones are read as well when they may be late.</param>
    private async Task<Outlook> OutlookAsync(BudgetScheme scheme, IReadOnlyList<BudgetTotal> totals, IReadOnlyList<EnvelopeMoveEntity> moves, DateOnly from, CancellationToken ct)
    {
        var today = clock.Today();
        var (week, lateFrom, last) = (BudgetCalendar.WeekStart(today), today.AddDays(-OccurrenceMatcher.LateDays), today.AddDays(SafeToSpend.WindowDays - 1));
        var dues = await DuesAsync(scheme, from < lateFrom ? from : lateFrom, today.AddYears(1), ct);
        var owing = dues.Where(d => d.IsOwing).ToList();
        var scheduled = owing.Where(d => d.Date <= last).ToList();
        var envelopes = scheme.Envelopes.Where(e => !(e.ArchivedFrom <= today)).Select(e =>
        {
            var input = Input(e, scheme, totals, moves);
            var bills = owing.Where(d => d.Cents < 0 && d.Counted.EnvelopeId == e.Id).ToList();
            return (Envelope: e, Input: input, Started: input.StartWeek <= today, Left: input.StartWeek <= today ? EnvelopeLedger.Figures(input, week, week.AddDays(6), today).LeftCents : 0, Bills: bills, InWindow: -bills.Where(d => d.Date <= last).Sum(d => d.Cents));
        }).ToList();
        var (spending, setAside) = (envelopes.Where(e => e.Envelope.Kind == EnvelopeKind.Spending).ToList(), envelopes.Where(e => e.Envelope.Kind == EnvelopeKind.SetAside).ToList());

        var ours = scheme.AccountIds;
        var cash = await balances.DetailAsync(db.Accounts.AsNoTracking().Where(a => ours.Contains(a.Id)), today, ct);
        var pay = owing.Where(d => d.Date > today && d.Cents > 0 && d.Item.Kind is RecurringKind.Income or RecurringKind.Transfer).Min(d => (DateOnly?)d.Date);
        var reservedFrom = SafeToSpend.ReservedFrom(today, pay);
        var spends = spending.Select(e => e.Envelope.Id).ToHashSet();
        var result = SafeToSpend.Calculate(
            cash.Values.Sum(b => b.Cents), today, pay, [.. scheduled.Where(d => !IsSpending(d)).Select(d => (d.Date, d.Cents))],
            [.. spending.Select(e => new SpendingReserve(EnvelopeLedger.WeeklyOn(e.Input, reservedFrom), [.. e.Bills.Select(b => (b.Date, -b.Cents))]))],
            [.. setAside.Select(e => (e.Left, e.InWindow))]);
        var basis = result.NextPay is not null ? SafeToSpendBasis.NextPay
            : scheduled.Count > 0 || envelopes.Count > 0 ? SafeToSpendBasis.NoPay : SafeToSpendBasis.NothingSetUp;
        return new(dues, new Contracts.V1.SafeToSpend
        {
            SafeCents = basis == SafeToSpendBasis.NothingSetUp ? 0 : result.SafeCents,
            Basis = basis,
            AsAt = today.ToProto(),
            NextPay = result.NextPay.ToProto(),
            NextPayKnown = result.NextPay is not null,
            ReservedFrom = result.ReservedFrom.ToProto(),
            CashCents = result.CashCents,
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
            Scheduled = { scheduled.Select(d => ToMessage(d, IsSpending(d) && d.Date >= reservedFrom)) },
            LeftInEnvelopesCents = spending.Sum(e => Math.Max(0, e.Left)),
        }, setAside.Where(e => e.Started).ToDictionary(e => e.Envelope.Id, e => (ToShortfall(e.Left, EnvelopeLedger.WeeklyOn(e.Input, today), e.Bills), Next(e.Bills))));

        bool IsSpending(Due due) => due.Cents < 0 && due.Counted.EnvelopeId is { } id && spends.Contains(id);

        EnvelopeShortfall? ToShortfall(long left, long weekly, List<Due> bills) =>
            EnvelopeLedger.Shortfall(left, weekly, today, [.. bills.Select(b => (b.Date, -b.Cents))]) is var (cents, due)
                ? new() { Cents = cents, Bill = ToMessage(bills.Where(b => b.Date == due).MinBy(b => b.Cents)!) } : null;

        IReadOnlyList<Due> Next(List<Due> bills) => bills.Exists(b => b.Date <= last) ? [.. bills.Where(b => b.Date <= last)] : [.. bills.Take(1)];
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
        Late = due.State == OccurrenceState.Late,
        AmountCents = due.Cents,
        CountsAs = due.Counted.Kind,
        EnvelopeId = due.Counted.EnvelopeId?.ToString() ?? "",
        FromReserve = fromReserve,
    };
}
