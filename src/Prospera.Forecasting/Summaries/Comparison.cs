namespace Prospera.Forecasting;

/// <summary>A run in a few figures. The difference is this run less the baseline.</summary>
/// <param name="DebtClearedOn">When each debt was last cleared, or null while it still owes. One that never owed anything isn't here, nor a card paid in full.</param>
/// <param name="LowestCashCents">The least that everyday, offset and savings accounts held together at the close of a day, first reached on <paramref name="LowestCashOn"/>.</param>
/// <param name="TaxSettledCents">Tax bills less refunds that fall within the run.</param>
public sealed record ScenarioSummary(long EndNetWorthCents, long NetWorthDifferenceCents, long InterestChargedCents,
    IReadOnlyDictionary<Guid, DateOnly?> DebtClearedOn, long LowestCashCents, DateOnly LowestCashOn, long TaxSettledCents);

public static class Comparison
{
    public static ScenarioSummary Summarise(ForecastResult baseline, ForecastResult scenario)
    {
        var net = NetWorthAtEnd(scenario);
        var (interest, tax) = (0L, 0L);
        foreach (var e in scenario.Events)
        {
            if (e.Kind == EventKind.InterestCharged) interest -= e.AmountCents;
            else if (e.Kind is EventKind.TaxBill or EventKind.TaxRefund) tax -= e.AmountCents;
        }

        var (lowest, on) = LowestCash(scenario);
        return new(net, net - NetWorthAtEnd(baseline), interest, Cleared(scenario), lowest, on, tax);
    }

    private static long NetWorthAtEnd(ForecastResult result) => result.Plan.Accounts.Sum(a => a.OpeningCents) + result.Events.Sum(e => e.AmountCents);

    private static Dictionary<Guid, DateOnly?> Cleared(ForecastResult result)
    {
        // Owing or not, and since when; only for debts that have owed something.
        var debts = result.Plan.Accounts
            .Where(a => a.Type is AccountType.Loan or AccountType.OtherDebt || a is { Type: AccountType.Card, Terms: CardTerms { PaidInFull: false } })
            .ToDictionary(a => a.Id, a => (Owing: a.OpeningCents < 0, Cleared: (DateOnly?)null));
        foreach (var e in result.Events)
        {
            if (!debts.TryGetValue(e.AccountId, out var debt)) continue;
            if (e.BalanceAfterCents < 0) debts[e.AccountId] = (true, null);
            else if (debt.Owing) debts[e.AccountId] = (false, e.Date);
        }

        return result.Plan.Accounts.Where(a => debts.TryGetValue(a.Id, out var debt) && (debt.Owing || debt.Cleared is not null))
            .ToDictionary(a => a.Id, a => debts[a.Id].Cleared);
    }

    private static (long Cents, DateOnly On) LowestCash(ForecastResult result)
    {
        var cash = result.Plan.Accounts.Where(a => a.Type is AccountType.Cash or AccountType.Offset or AccountType.Savings).ToDictionary(a => a.Id);
        var total = cash.Values.Sum(a => a.OpeningCents);
        var (lowest, on) = ((long?)null, result.Plan.Start);
        var events = result.Events;

        // The first day may have no events, and closes as it opened.
        if (events.Count == 0 || events[0].Date > on) lowest = total;
        for (var i = 0; i < events.Count; i++)
        {
            if (cash.ContainsKey(events[i].AccountId)) total += events[i].AmountCents;
            var closes = i == events.Count - 1 || events[i + 1].Date > events[i].Date;
            if (closes && !(total >= lowest)) (lowest, on) = (total, events[i].Date);
        }

        return (lowest ?? total, on);
    }
}
