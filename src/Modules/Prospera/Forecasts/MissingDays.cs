using Prospera.Server.Budgets;

namespace Prospera.Server.Forecasts;

/// <summary>What came or went in the weeks an average is of, by account.</summary>
/// <param name="ByAccount">What each account comes to over all the weeks: one whose records end before the others' has its own weeks' sum stretched over the rest.</param>
/// <param name="Stretched">Those that were.</param>
/// <param name="Moved">Those that the others have taken over from. Their days without records are days without money, so nothing is filled in for them.</param>
/// <param name="AddedCents">What the stretching added to the sum of all of them.</param>
internal sealed record Covered(IReadOnlyDictionary<Guid, long> ByAccount, IReadOnlyList<Guid> Stretched, IReadOnlySet<Guid> Moved, long AddedCents);

/// <summary>
/// What usually comes or goes in the days that an account has no records of. Its weeks without records aren't weeks without spending, so they are left out of
/// its average. And its balance is as old as the records, so without this a forecast would begin with what was spent since then still in the account.
/// </summary>
internal static class MissingDays
{
    /// <summary>The most days that are filled in: as many weeks as the averages are of. An account with none for longer is taken to be used no more.</summary>
    public const int Most = 7 * Weeks.Most;

    /// <summary>With fewer full weeks than this, an account that stopped before the others says too little of what it would have gone on with.</summary>
    public const int LeastWeeks = 4;

    /// <summary>
    /// What each account comes to over the weeks. One that the others have taken over from, as after a change of bank, isn't stretched: the others show it.
    /// </summary>
    /// <param name="counted">What came or went in the weeks and counts, more than zero for the way that is asked. What counts for all of the weeks already, such as a yearly bill for a quarter of itself, isn't stretched.</param>
    /// <param name="ends">The last day there are records for, of the accounts whose records are old.</param>
    public static Covered Of(Weeks weeks, IReadOnlyCollection<(Guid Account, DateOnly On, long Cents, bool ForAll)> counted, IReadOnlyDictionary<Guid, DateOnly> ends)
    {
        var (by, stretched, moved, added) = (new Dictionary<Guid, long>(), new List<Guid>(), new HashSet<Guid>(), 0L);
        foreach (var account in counted.GroupBy(c => c.Account).OrderBy(g => g.Key))
        {
            var all = account.Sum(c => c.Cents);
            by[account.Key] = all;
            if (!ends.TryGetValue(account.Key, out var end) || Full(weeks, end) is not (> 0 and var full) || full == weeks.Count) continue;
            var last = weeks.From.AddDays((7 * full) - 1);
            // The week that the records end in may lack some, so it is left out like those after it.
            var own = account.Where(c => c.On <= last).Sum(c => c.Cents);
            if (own <= 0) continue;
            if (HasMoved(account.Key, own, last, full))
            {
                moved.Add(account.Key);
                continue;
            }

            if (full < LeastWeeks) continue;
            by[account.Key] = all + Added(weeks, account, full);
            added += by[account.Key] - all;
            stretched.Add(account.Key);
        }

        return new(by, stretched, moved, added);

        // Whether the others have had more since then, by half of what this one had or more. Those that are old too say nothing of it, even when they end a few days later.
        bool HasMoved(Guid account, long own, DateOnly last, int full)
        {
            var others = counted.Where(c => c.Account != account && !ends.ContainsKey(c.Account)).ToList();
            var (before, after, rest) = ((Int128)others.Where(c => c.On <= last).Sum(c => c.Cents), (Int128)others.Where(c => c.On > last).Sum(c => c.Cents), weeks.Count - full);
            return 2 * ((after * full) - (before * rest)) >= (Int128)own * rest;
        }
    }

    /// <summary>What the stretching of these accounts adds to a part of what counts, such as one category's.</summary>
    public static long Added(Weeks weeks, IEnumerable<(Guid Account, DateOnly On, long Cents, bool ForAll)> part, IReadOnlyDictionary<Guid, DateOnly> ends, IReadOnlyList<Guid> stretched) =>
        part.Where(c => stretched.Contains(c.Account)).GroupBy(c => c.Account).Sum(a => Added(weeks, a, Full(weeks, ends[a.Key])));

    private static long Added(Weeks weeks, IEnumerable<(Guid Account, DateOnly On, long Cents, bool ForAll)> account, int full)
    {
        var (last, own) = (weeks.From.AddDays((7 * full) - 1), account.Where(c => !c.ForAll).ToList());
        return Forecasting.Rates.Portion(own.Where(c => c.On <= last).Sum(c => c.Cents), weeks.Count, full) - own.Sum(c => c.Cents);
    }

    /// <summary>What some days before the start come to when each has its month's part, in ten-thousandths, of a cost that is evened out over the year.</summary>
    public static long InMonths(long cents, int days, DateOnly start, IReadOnlyList<int> months) =>
        Forecasting.Rates.Portion(cents, Enumerable.Range(1, days).Sum(d => (long)months[start.AddDays(-d).Month - 1]), 10_000L * days);

    /// <summary>How many of the weeks have records up to a day, all of the week.</summary>
    public static int Full(Weeks weeks, DateOnly end) =>
        end >= weeks.To ? weeks.Count : Math.Max(0, (BudgetCalendar.WeekStart(end.AddDays(1), DayOfWeek.Monday).DayNumber - weeks.From.DayNumber) / 7);

    /// <summary>What the old accounts of a budget lack of a weekly amount, one way: each its own part of it, for its own days.</summary>
    /// <param name="weekly">What the forecast takes a week to come to, for the whole budget.</param>
    /// <param name="parts">What each account comes to; null or nothing when no records say it, and then it is all the main one's.</param>
    /// <param name="days">How many days each old account lacks.</param>
    /// <returns>For each account that lacks something, how much, rounded up for money out and down for money in.</returns>
    public static IReadOnlyDictionary<Guid, long> Lacking(long weekly, Covered? parts, IReadOnlyDictionary<Guid, int> days, Guid main, bool moneyOut)
    {
        var lacks = new Dictionary<Guid, long>();
        // Refunds can have made an account's part less than nothing, and then it has none.
        var some = parts?.ByAccount.Where(p => p.Value > 0).ToList() is { Count: > 0 } known ? known : [KeyValuePair.Create(main, 1L)];
        var total = some.Aggregate((Int128)0, (sum, p) => sum + p.Value);
        foreach (var (account, part) in some)
        {
            if (weekly <= 0 || !days.TryGetValue(account, out var its) || parts?.Moved.Contains(account) == true) continue;
            var cents = Divided((Int128)weekly * part * its, total * 7, moneyOut);
            if (cents > 0) lacks[account] = cents;
        }

        return lacks;
    }

    /// <summary>What so many days of a weekly amount come to.</summary>
    public static long Part(long weekly, int days, bool moneyOut) => Divided((Int128)weekly * days, 7, moneyOut);

    private static long Divided(Int128 cents, Int128 by, bool moneyOut) => (long)((cents + (moneyOut ? by - 1 : 0)) / by);
}
