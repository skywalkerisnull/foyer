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

    /// <summary>What those envelopes spend less on each day from each account, as <see cref="Spared"/> adds it up.</summary>
    public static IReadOnlyDictionary<(DateOnly On, Guid Account), long> SparedByDay(ForecastResult without, ForecastResult with)
    {
        var (repaying, days) = (with.Plan.Spending.Where(l => l.Repays is not null).Select(l => l.Id).ToHashSet(), new Dictionary<(DateOnly, Guid), long>());
        if (repaying.Count == 0) return days;
        foreach (var e in without.Events.Where(IsIt)) days[(e.Date, e.AccountId)] = days.GetValueOrDefault((e.Date, e.AccountId)) - e.AmountCents;
        foreach (var e in with.Events.Where(IsIt)) days[(e.Date, e.AccountId)] = days.GetValueOrDefault((e.Date, e.AccountId)) + e.AmountCents;
        return days;

        bool IsIt(Event e) => e.Kind == EventKind.Spending && repaying.Contains(e.SourceId);
    }

    /// <summary>The everyday, offset and savings accounts that close a day below zero, in the plan's order.</summary>
    public static IReadOnlyList<BelowZero> BelowZero(ForecastResult result)
    {
        var (start, end) = (result.Plan.Start, result.Plan.End);
        var accounts = result.Plan.Accounts.Where(a => a.Type.HoldsCash()).ToDictionary(a => a.Id, a => (Since: start, Cents: a.OpeningCents, Below: (BelowZero?)null));
        foreach (var e in result.Events)
        {
            if (!accounts.TryGetValue(e.AccountId, out var account)) continue;
            if (e.Date > account.Since) account = (e.Date, account.Cents, Closed(e.AccountId, account, e.Date));
            accounts[e.AccountId] = account with { Cents = e.BalanceAfterCents };
        }

        return [.. result.Plan.Accounts.Where(a => accounts.ContainsKey(a.Id)).Select(a => Closed(a.Id, accounts[a.Id], end.AddDays(1))).OfType<BelowZero>()];

        // The balance held from one day until another.
        BelowZero? Closed(Guid id, (DateOnly Since, long Cents, BelowZero? Below) account, DateOnly until)
        {
            var (since, cents, below) = account;
            if (cents >= 0) return below;
            below ??= new(id, result.Plan.Accounts.First(a => a.Id == id).Name, since, cents, since, 0);
            if (cents < below.LowestCents) below = below with { LowestCents = cents, LowestOn = since };
            return below with { Days = below.Days + until.DayNumber - since.DayNumber };
        }
    }

    private static long NetWorthAtEnd(ForecastResult result) => result.Plan.Accounts.Sum(a => a.OpeningCents) + result.Events.Sum(e => e.AmountCents);

    internal static Dictionary<Guid, DateOnly?> Cleared(ForecastResult result)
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

/// <summary>An account that closes some days below zero.</summary>
/// <param name="From">The first of them.</param>
/// <param name="LowestOn">The first day it closes that low.</param>
/// <param name="Days">How many there are, in one run or several.</param>
public sealed record BelowZero(Guid Account, string Name, DateOnly From, long LowestCents, DateOnly LowestOn, int Days);
