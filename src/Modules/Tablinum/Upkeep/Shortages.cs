namespace Tablinum.Upkeep;

/// <summary>One job's need of a consumable the next time it's done.</summary>
public sealed record Need(string Job, DateOnly Due, int Amount);

/// <param name="ShortBy">How many more are needed for every job that uses it to be done once.</param>
/// <param name="By">The first day there won't be enough.</param>
/// <param name="For">The job that day.</param>
public sealed record Shortage(int ShortBy, DateOnly By, string For);

public static class Shortages
{
    /// <summary>What's left goes to the jobs in the order they're due. Null when there's enough for each to be done once.</summary>
    public static Shortage? Of(int left, IEnumerable<Need> needs)
    {
        var needed = 0;
        Need? first = null;
        foreach (var need in needs.OrderBy(n => n.Due).ThenBy(n => n.Job, StringComparer.OrdinalIgnoreCase))
        {
            needed += need.Amount;
            if (first is null && needed > left) first = need;
        }

        return first is null ? null : new Shortage(needed - left, first.Due, first.Job);
    }
}
