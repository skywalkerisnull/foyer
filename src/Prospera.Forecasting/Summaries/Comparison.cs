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

    /// <summary>
    /// How much less each envelope that pays a repayment spends in one run than in another, by what the runs spent. The runs differ
    /// only in what changes repayments. What an envelope puts into accounts isn't spent.
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name, long Cents)> Spared(ForecastResult without, ForecastResult with)
    {
        var (before, after) = (Spent(without), Spent(with));
        return [.. with.Plan.Spending.Where(l => l.Repays is not null).DistinctBy(l => l.Id)
            .Select(l => (l.Id, l.Name, Cents: before.GetValueOrDefault(l.Id) - after.GetValueOrDefault(l.Id))).Where(l => l.Cents != 0)];

        static Dictionary<Guid, long> Spent(ForecastResult result) =>
            result.Events.Where(e => e.Kind == EventKind.Spending).GroupBy(e => e.SourceId).ToDictionary(e => e.Key, e => -e.Sum(each => each.AmountCents));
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
        var cash = result.Plan.Accounts.Where(a => a.Type.HoldsCash()).ToDictionary(a => a.Id);
        return LowestClose(result.Plan.Start, cash.Values.Sum(a => a.OpeningCents), result.Events.Where(e => cash.ContainsKey(e.AccountId)).Select(e => (e.Date, e.AmountCents)));
    }

    /// <summary>The least something held at the close of a day, and the first day it did.</summary>
    /// <param name="changes">Its changes from the start on, in order of date.</param>
    public static (long Cents, DateOnly On) LowestClose(DateOnly start, long openingCents, IEnumerable<(DateOnly Date, long Cents)> changes)
    {
        var (total, day) = (openingCents, start);
        var (lowest, on) = ((long?)null, start);
        foreach (var (date, cents) in changes)
        {
            if (date > day) Close();
            (total, day) = (total + cents, date);
        }

        Close();
        return (lowest!.Value, on);

        void Close()
        {
            if (!(total >= lowest)) (lowest, on) = (total, day);
        }
    }
}
