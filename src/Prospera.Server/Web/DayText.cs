using System.Globalization;
using Date = Google.Type.Date;

namespace Prospera.Server.Web;

/// <summary>Dates as people read and type them.</summary>
internal static class DayText
{
    private static readonly string[] Typed = ["yyyy-MM-dd", "d/M/yyyy", "d MMM yyyy", "d MMMM yyyy"];

    public static DateOnly ToDay(this Date date) => new(date.Year, date.Month, date.Day);

    /// <summary><c>25 Dec 2026</c>.</summary>
    public static string Short(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string Short(Date date) => Short(date.ToDay());

    /// <summary>In a sentence: <c>25 December 2026</c>.</summary>
    public static string Long(Date date) => date.ToDay().ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>25 Dec 2026, 8:14 pm</c>.</summary>
    public static string Time(DateTime time) => $"{Short(DateOnly.FromDateTime(time))}, {Hour(time)}";

    /// <summary><c>8:14 pm</c>.</summary>
    public static string Hour(DateTime time) => time.ToString("h:mm ", CultureInfo.InvariantCulture) + (time.Hour < 12 ? "am" : "pm");

    /// <summary>For a heading over that day's rows: <c>Friday 25 December</c>, with the year when it isn't this one.</summary>
    public static string Heading(DateOnly day, DateOnly today) =>
        day.ToString(day.Year == today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>For a date input's value and for an address.</summary>
    public static string ForInput(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Reads what a date input sends, or a date typed day first where the browser has no date input.</summary>
    public static bool TryParse(string? text, out DateOnly day) =>
        DateOnly.TryParseExact(text?.Trim(), Typed, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}
