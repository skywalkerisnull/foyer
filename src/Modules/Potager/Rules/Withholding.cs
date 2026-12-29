namespace Potager.Rules;

/// <summary>A spray, as it bears on one thing that was growing where it went.</summary>
/// <param name="StartedOn">When that went in. After the spray, it isn't covered.</param>
/// <param name="On">The spray's day at home.</param>
/// <param name="Days">Days before picking, from the label. Null when it doesn't say, or nobody has said.</param>
public sealed record Sprayed(Guid SprayId, Guid ProductId, string Product, DateTimeOffset At, DateOnly On, int? Days, DateOnly StartedOn);

/// <param name="Until">The first day it may be picked, by the label. Null when no days are running.</param>
/// <param name="By">The spray that says so.</param>
/// <param name="Unsaid">The latest whose days nobody knows.</param>
public sealed record Held(DateOnly? Until, Sprayed? By, Sprayed? Unsaid)
{
    /// <summary>"No picking until Tuesday 5 January." It never says that picking is safe.</summary>
    public string Says(DateOnly today) => string.Join(" ", new[] { Until is { } until ? $"No picking until {JobRules.Day(until, today)}." : "", Unsaid is { } spray ? $"Sprayed {JobRules.Day(spray.On, today)} with {spray.Product}: check the label before picking." : "" }.Where(t => t.Length > 0));

    /// <summary>For something that was picked: "Picked too early: sprayed yesterday with Copper, 3 days on the label."</summary>
    public string Picked(DateOnly today) => string.Join(" ", new[]
    {
        By is { } by ? $"Picked too early: sprayed {JobRules.Day(by.On, today)} with {by.Product}, {by.Days} {(by.Days == 1 ? "day" : "days")} on the label." : "",
        Unsaid is { } spray ? $"Sprayed {JobRules.Day(spray.On, today)} with {spray.Product}, with no days before picking recorded: check the label." : "",
    }.Where(t => t.Length > 0));
}

/// <summary>Days before picking. The label's days are whole ones: the day of spraying isn't one of them, so it's never shorter than the label says.</summary>
public static class Withholding
{
    /// <summary>The first day it may be picked, or sprayed again. None on the label is no wait.</summary>
    public static DateOnly Clear(DateOnly on, int days) => days == 0 ? on : on.AddDays(days + 1);

    /// <summary>What's in the way of picking on a day. Null when nothing is.</summary>
    /// <param name="recorded">When a harvest was written down: one from before a spray that same day isn't caught by it.</param>
    public static Held? On(DateOnly day, IEnumerable<Sprayed> sprays, DateTimeOffset? recorded = null)
    {
        ArgumentNullException.ThrowIfNull(sprays);
        var before = sprays.Where(s => s.StartedOn <= s.On && s.On <= day && !(s.On == day && recorded < s.At)).ToList();
        var by = before.Where(s => s.Days is { } days && day < Clear(s.On, days)).MaxBy(s => Clear(s.On, s.Days!.Value));
        var unsaid = before.Where(s => s.Days is null).MaxBy(s => s.At);
        return by is null && unsaid is null ? null : new(by is null ? null : Clear(by.On, by.Days!.Value), by, unsaid);
    }

    /// <summary>The day the last of its known days is over, past or to come. Null when there are none.</summary>
    public static DateOnly? Last(IEnumerable<Sprayed> sprays) => sprays.Where(s => s.StartedOn <= s.On && s.Days is > 0).Select(s => (DateOnly?)Clear(s.On, s.Days!.Value)).Max();
}
