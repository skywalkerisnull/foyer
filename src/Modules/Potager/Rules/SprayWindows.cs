namespace Potager.Rules;

/// <summary>When to tell someone who asked for a good time to spray.</summary>
public static class SprayWindows
{
    /// <summary>People are told between these: nobody is woken for it.</summary>
    public static readonly TimeOnly Morning = new(6, 0), Evening = new(18, 0), Night = new(21, 0);
    private static readonly TimeSpan Before = TimeSpan.FromHours(1);

    /// <summary>
    /// The window to tell of now, if there is one: an hour before it starts, or as late as leaves an hour of it; and in the evening, one that starts tomorrow before noon, as an hour before might be too early in the day.
    /// </summary>
    public static SpraySpell? Tell(DateTimeOffset now, TimeZoneInfo home, IReadOnlyList<SpraySpell> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var here = TimeZoneInfo.ConvertTime(now, home);
        var time = TimeOnly.FromDateTime(here.DateTime);
        if (time < Morning || time >= Night) return null;
        if (windows.Where(w => w.From <= now + Before && w.To >= now + Before).Take(1).ToList() is [var soon]) return soon;
        var tomorrow = DateOnly.FromDateTime(here.DateTime).AddDays(1);
        return time >= Evening && windows.Where(w => TimeZoneInfo.ConvertTime(w.From, home) is var from && DateOnly.FromDateTime(from.DateTime) == tomorrow && from.Hour < 12).Take(1).ToList() is [var morning] ? morning : null;
    }
}
