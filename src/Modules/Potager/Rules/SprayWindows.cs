namespace Potager.Rules;

/// <summary>When someone may be told, by the clock at home (<see cref="GardenSettings"/>).</summary>
/// <param name="From">Nobody is told before this,</param>
/// <param name="To">or from this on: nobody is woken for it.</param>
/// <param name="Evening">From this on, of a time the next morning.</param>
/// <param name="Before">How long before it starts.</param>
public sealed record SprayTelling(TimeOnly From, TimeOnly To, TimeOnly Evening, TimeSpan Before)
{
    public static SprayTelling Usual { get; } = new(new(6, 0), new(21, 0), new(18, 0), TimeSpan.FromHours(1));
}

/// <summary>When to tell someone who asked for a good time to spray.</summary>
public static class SprayWindows
{
    private static readonly TimeSpan Left = TimeSpan.FromHours(1);

    /// <summary>
    /// The window to tell of now, if there is one: as long before it starts as the home has it, or as late as leaves an hour of it; and in the evening, one that starts tomorrow before noon, as just before might be too early in the day.
    /// </summary>
    public static SpraySpell? Tell(DateTimeOffset now, TimeZoneInfo home, IReadOnlyList<SpraySpell> windows, SprayTelling telling)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(telling);
        var here = TimeZoneInfo.ConvertTime(now, home);
        var time = TimeOnly.FromDateTime(here.DateTime);
        if (time < telling.From || time >= telling.To) return null;
        if (windows.Where(w => w.From <= now + telling.Before && w.To >= now + Left).Take(1).ToList() is [var soon]) return soon;
        var tomorrow = DateOnly.FromDateTime(here.DateTime).AddDays(1);
        return time >= telling.Evening && windows.Where(w => TimeZoneInfo.ConvertTime(w.From, home) is var from && DateOnly.FromDateTime(from.DateTime) == tomorrow && from.Hour < 12).Take(1).ToList() is [var morning] ? morning : null;
    }
}
