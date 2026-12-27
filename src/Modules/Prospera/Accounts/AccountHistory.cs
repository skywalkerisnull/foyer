namespace Prospera.Server.Accounts;

/// <summary>An account's balances up to a day, from one read of everything recorded on it.</summary>
/// <param name="Valued">Whether its balance comes from recorded values, instead of from transactions or what it holds.</param>
/// <param name="OpeningCents">What it opened with; zero for one that is valued or has holdings.</param>
/// <param name="ClosedOn">The last day it has a balance on; null while it is open.</param>
/// <param name="Days">Its balance at the end of each day with something recorded, in order. A valued account's are its values, and one with
/// holdings has a day for each price too; the others begin on the opening date.</param>
internal sealed record AccountHistory(bool Valued, long OpeningCents, DateOnly? ClosedOn, IReadOnlyList<(DateOnly Date, long Cents)> Days)
{
    private const int PaceMonths = 3;

    /// <summary>The balance at the end of a day; null when it wasn't open then, as <see cref="AccountBalances.DetailAsync"/> has it.</summary>
    public long? On(DateOnly day)
    {
        if (ClosedOn < day) return null;
        long? cents = null;
        foreach (var each in Days)
        {
            if (each.Date > day) break;
            cents = each.Cents;
        }

        return cents;
    }

    /// <summary>The lowest balance there has been, which on a debt is the most that was owed.</summary>
    public long Lowest => Days.Aggregate(Valued ? long.MaxValue : OpeningCents, (low, day) => Math.Min(low, day.Cents)) is var lowest && lowest == long.MaxValue ? 0 : lowest;

    /// <summary>
    /// What it gained lately and between which days. From transactions or holdings: over three months, or since the end of the first day with money
    /// in it when that is later, because the first deposit isn't a pace. From values: between the latest and the last one at least
    /// three months before it. Null when that can't be told.
    /// </summary>
    public (long Gain, DateOnly From, DateOnly To)? Gained(DateOnly today)
    {
        if (Days.Count == 0) return null;
        if (Valued)
        {
            var latest = Days[^1];
            var earlier = Days.LastOrDefault(d => d.Date <= latest.Date.AddMonths(-PaceMonths));
            return earlier.Date == default ? null : (latest.Cents - earlier.Cents, earlier.Date, latest.Date);
        }

        var from = today.AddMonths(-PaceMonths);
        var first = OpeningCents != 0 ? Days[0] : Days.FirstOrDefault(d => d.Cents != 0, Days[0]);
        var start = first.Date > from ? first : (Date: from, Cents: On(from) ?? 0);
        return (Days[^1].Cents - start.Cents, start.Date, today);
    }
}
