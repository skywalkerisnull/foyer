using System.Globalization;

namespace Mise.Server.Plans;

/// <summary>Weeks of the plan and its shopping list. They start on the home's day (<see cref="WeekRule"/>), Saturday until somebody says otherwise: the big shop is on Saturday.</summary>
public static class Weeks
{
    private const string Format = "yyyy-MM-dd";

    public static DateOnly StartOf(DateOnly date, DayOfWeek first) => date.AddDays(-(((int)date.DayOfWeek - (int)first + 7) % 7));

    /// <summary>
    /// The day that says which week a form is for. The day halfway through is in the same list's week whichever day weeks start on later (<see cref="WeekChange"/>),
    /// so a page left open, or a tick waiting on a phone, still finds its list.
    /// </summary>
    public static DateOnly Middle(DateOnly weekStart) => weekStart.AddDays(3);

    public static IEnumerable<DateOnly> Days(DateOnly weekStart) => Enumerable.Range(0, 7).Select(weekStart.AddDays);

    public static bool TryParse(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text?.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static string ToText(DateOnly date) => date.ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>Today in the household's time zone (Home:TimeZone, default Australia/Brisbane).</summary>
    public static DateOnly Today(TimeProvider clock, IConfiguration configuration) => LocalDate(clock.GetUtcNow(), configuration);

    /// <summary>The household's date at <paramref name="instant"/> (Home:TimeZone, default Australia/Brisbane).</summary>
    public static DateOnly LocalDate(DateTimeOffset instant, IConfiguration configuration) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone(configuration)).DateTime);

    /// <summary>The household's time zone (Home:TimeZone, default Australia/Brisbane; UTC when unknown).</summary>
    public static TimeZoneInfo Zone(IConfiguration configuration)
    {
        var zoneId = configuration["Home:TimeZone"] ?? "Australia/Brisbane";
        return TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
    }
}
