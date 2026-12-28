using System.Globalization;
using Feeding.Contracts.V1;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.Configuration;

namespace Feeding.Module.Web;

/// <summary>The clock on the family's wall: Foyer's own setting for where home is.</summary>
public sealed class Household(IConfiguration configuration, TimeProvider clock)
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>Asked for each time: it can be changed in Foyer's settings, and holds from then. .NET keeps the zones it has read.</summary>
    public TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById(configuration["Home:TimeZone"] ?? "Australia/Brisbane");
    public DateTime Now => LocalTimes.ToLocal(clock.GetUtcNow().UtcDateTime, Zone);
    public DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    public DateOnly Today => DateOnly.FromDateTime(Now);

    /// <summary>The server's time, for the page to count from: a phone's clock may be wrong.</summary>
    public string ServerTime => clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>How many seconds are left of today, for the page to know when it's out of date.</summary>
    public int Left => (int)Math.Ceiling((LocalTimes.StartOf(Today.AddDays(1), Zone) - clock.GetUtcNow().UtcDateTime).TotalSeconds);

    /// <summary>When something was eaten, or only its day if the time is of another.</summary>
    public string When(string day, Timestamp at) => IsOn(day, at) ? When(at) : Day(DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture)) is { Length: > 0 } said ? said : "today";
    public bool IsOn(string day, Timestamp at) => Local(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == day;

    public DateTime Local(Timestamp at) => LocalTimes.ToLocal(at.ToDateTime(), Zone);
    public string Time(Timestamp at) => Local(at).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"11:40", or with its day when that isn't today.</summary>
    public string When(Timestamp at) => Day(DateOnly.FromDateTime(Local(at))) is { Length: > 0 } day ? $"{day} {Time(at)}" : Time(at);

    /// <summary>Nothing for today; "yesterday", "tomorrow", or "Sat 26 Dec". One of another year has its whole date, unless that's only just over the new year.</summary>
    public string Day(DateOnly day) => Day(day, Today);
    internal static string Day(DateOnly day, DateOnly today) => (day.DayNumber - today.DayNumber) switch
    {
        0 => "", -1 => "yesterday", 1 => "tomorrow",
        var away => day.ToString(day.Year == today.Year || Math.Abs(away) <= 180 ? "ddd d MMM" : "dd/MM/yyyy", English),
    };

    /// <summary>The same for a day as the API sends it, and "today" for today.</summary>
    public string Day(string date) => Day(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)) is { Length: > 0 } day ? day : "today";

    public int MinutesSince(Timestamp at) => Math.Max(0, (int)(clock.GetUtcNow() - at.ToDateTimeOffset()).TotalMinutes);

    /// <summary>To the end of the minute: "in 5m" is never too soon.</summary>
    public int MinutesUntil(Timestamp at) => Math.Max(0, (int)Math.Ceiling((at.ToDateTimeOffset() - clock.GetUtcNow()).TotalMinutes));

    /// <summary>Whether a breastfeed nobody has said the length of may still be going: after three hours it was only never timed.</summary>
    public bool StillGoing(Timestamp began) => began.ToDateTimeOffset() <= clock.GetUtcNow() && MinutesSince(began) < 180;

    /// <summary>Why a dose is, or would be, wrong.</summary>
    public string Against(GetDoseCheckResponse check) => string.Join(" ", new[]
    {
        check.Unsaid ? "Nobody has said this child has it." : "",
        check.NearTime is { } near ? $"There's another dose at {When(near)}, and it needs {check.Medicine.ForBaby.Limits.IntervalHours}h between doses." : "",
        check.Given > 0 ? $"That makes {check.Given} in {check.Medicine.ForBaby.Limits.PeriodHours}h, and the most is {check.Medicine.ForBaby.Limits.MaxDoses}." : "",
    }.Where(s => s.Length > 0));

    /// <summary>"2h 10m". assets/feeding.js writes it the same way.</summary>
    public static string Span(int minutes) => minutes < 60 ? $"{minutes}m" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";

    /// <summary>
    /// What a date box and a time box say, as an instant. A mistake is added under <paramref name="time"/>. One that still reads as
    /// <paramref name="was"/> is that, to the second, and the same one of an hour that came twice.
    /// Any other in such an hour is the last that has been.
    /// </summary>
    public Timestamp? Instant(Posted posted, string date, string time, Dictionary<string, string> errors, Timestamp? was = null)
    {
        if (!DateTime.TryParseExact($"{posted[date]} {posted[time]}", ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            errors[time] = "Enter a date and a time.";
            return null;
        }

        if (was is not null && Local(was) is var before && before.AddTicks(-(before.Ticks % TimeSpan.TicksPerMinute)) == local) return was;
        if (LocalTimes.TryToPast(local, Zone, clock.GetUtcNow().UtcDateTime, out var utc)) return Timestamp.FromDateTime(utc);
        errors[time] = $"The clocks went forward past {posted[time]} that day. Choose another time.";
        return null;
    }

    /// <summary>
    /// The same for something eaten, on the day it was put down for: today's app can tick a past day with the time it was then. That day is the
    /// one shown and changed, and with neither box touched it stays exactly as it was.
    /// </summary>
    public Timestamp? Instant(Posted posted, string day, Timestamp was, Dictionary<string, string> errors) =>
        posted["date"] == day && posted["time"] == Time(was) ? was : Instant(posted, "date", "time", errors, IsOn(day, was) ? was : null);
}
