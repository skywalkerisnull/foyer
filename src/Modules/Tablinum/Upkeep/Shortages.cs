namespace Tablinum.Upkeep;

/// <summary>One job's need of a consumable the next time it's done.</summary>
public sealed record Need(string Job, DateOnly Due, int Amount);

/// <param name="ShortBy">How many more are needed for every job that uses it to be done once.</param>
/// <param name="By">The first day there won't be enough; null when it's for a battery nobody can say the day of.</param>
/// <param name="For">The job that day.</param>
public sealed record Shortage(int ShortBy, DateOnly? By, string For);

public static class Shortages
{
    public const string NextLow = "The next battery that runs low";

    /// <summary>
    /// What's left goes to the jobs in the order they're due. Null when there's enough for each to be done once, and then for <paramref name="spare"/>: the most
    /// that any one room's battery takes, as it can run low any day.
    /// </summary>
    public static Shortage? Of(int left, IEnumerable<Need> needs, int spare = 0)
    {
        var needed = 0;
        Need? first = null;
        foreach (var need in needs.OrderBy(n => n.Due).ThenBy(n => n.Job, StringComparer.OrdinalIgnoreCase))
        {
            needed += need.Amount;
            if (first is null && needed > left) first = need;
        }

        if (first is not null) return new Shortage(needed - left, first.Due, first.Job);
        return left - needed < spare ? new Shortage(spare - (left - needed), null, NextLow) : null;
    }
}
