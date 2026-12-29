namespace Potager.Rules;

/// <summary>A spray, as it bears on one thing it's recorded on. Whether that was in the ground is asked when it's recorded, and not again.</summary>
/// <param name="On">The spray's day at home.</param>
/// <param name="Days">Days before picking, from the label. Null when it doesn't say, or nobody has said.</param>
/// <param name="Check">The label is to be checked whatever its days are: they've been taken off the product, and nobody has said whether they were wrong here.</param>
public sealed record Sprayed(Guid SprayId, Guid ProductId, string Product, DateTimeOffset At, DateOnly On, int? Days, bool Check = false);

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
        By is { } by ? $"Picked too early: sprayed {About(by, today)}." : "",
        Unsaid is { } spray ? $"Sprayed {About(spray, today)}: check the label." : "",
    }.Where(t => t.Length > 0));

    /// <summary>For something picked from nobody has said where, when it may be from this tree: "It doesn't say where from, and Lemon was sprayed yesterday with Copper, 14 days on the label."</summary>
    public string PickedPerhaps(string tree, DateOnly today) => $"It doesn't say where from, and {tree} was sprayed {string.Join(", and ", new[] { By, Unsaid }.OfType<Sprayed>().Select(s => About(s, today)))}.";

    private static string About(Sprayed s, DateOnly today) => $"{JobRules.Day(s.On, today)} with {s.Product}, {(s.Days is { } days ? $"{days} {(days == 1 ? "day" : "days")} on the label" : "with no days before picking recorded")}";
}

/// <summary>Days before picking. The label's days are whole ones: the day of spraying isn't one of them, so it's never shorter than the label says.</summary>
public static class Withholding
{
    /// <summary>The first day it may be picked, or sprayed again. None on the label is no wait.</summary>
    public static DateOnly Clear(DateOnly on, int days) => days == 0 ? on : on.AddDays(days + 1);

    /// <summary>The label's days, when they've been changed since and nobody has said which are right for it: the longer.</summary>
    public static int? Longer(int? own, int? asked) => own is { } days && asked is { } others ? Math.Max(days, others) : own;

    /// <summary>What's in the way of picking on a day. Null when nothing is.</summary>
    /// <param name="recorded">When a harvest was written down: one from before a spray that same day isn't caught by it.</param>
    public static Held? On(DateOnly day, IEnumerable<Sprayed> sprays, DateTimeOffset? recorded = null)
    {
        ArgumentNullException.ThrowIfNull(sprays);
        var before = sprays.Where(s => s.On <= day && !(s.On == day && recorded < s.At)).ToList();
        var by = before.Where(s => s.Days is { } days && day < Clear(s.On, days)).MaxBy(s => Clear(s.On, s.Days!.Value));
        var unsaid = before.Where(s => s.Days is null || s.Check).MaxBy(s => s.At) is { } its ? its with { Days = null } : null;
        return by is null && unsaid is null ? null : new(by is null ? null : Clear(by.On, by.Days!.Value), by, unsaid);
    }

    /// <summary>The day the last of its known days is over, past or to come. Null when there are none.</summary>
    public static DateOnly? Last(IEnumerable<Sprayed> sprays) => sprays.Where(s => s.Days is > 0).Select(s => (DateOnly?)Clear(s.On, s.Days!.Value)).Max();
}
