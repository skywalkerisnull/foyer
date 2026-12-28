using System.Globalization;

namespace Prospera.Server.Web;

/// <summary>A number of days that somebody chose, as it's said: in weeks where it is whole weeks.</summary>
internal static class SpanText
{
    private static readonly string[] Numbers = ["two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    /// <summary>"a week", "five weeks" or "40 days".</summary>
    public static string Of(int days) => Weeks(days) switch
    {
        0 => Days(days),
        1 => "a week",
        var weeks => $"{(weeks - 2 < Numbers.Length ? Numbers[weeks - 2] : Text(weeks))} weeks",
    };

    /// <summary>After "the next": "week", "five weeks" or "40 days".</summary>
    public static string Next(int days) => Weeks(days) == 1 ? "week" : days == 1 ? "day" : Of(days);

    /// <summary>For a button: "1 week", "5 weeks" or "40 days".</summary>
    public static string Short(int days) => Weeks(days) switch { 0 => Days(days), 1 => "1 week", var weeks => $"{Text(weeks)} weeks" };

    public static string Days(int days) => days == 1 ? "1 day" : $"{Text(days)} days";

    /// <summary>How many weeks it is; 0 when it isn't whole ones.</summary>
    private static int Weeks(int days) => days > 0 && days % 7 == 0 ? days / 7 : 0;

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}
