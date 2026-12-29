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

    /// <summary>Today where home is, whoever looks and wherever they are.</summary>
    public static DateOnly Today(TimeProvider clock, IZones zones) => LocalDate(clock.GetUtcNow(), zones);

    /// <summary>The date where home is at <paramref name="instant"/>.</summary>
    public static DateOnly LocalDate(DateTimeOffset instant, IZones zones) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zones.Home).DateTime);
}
