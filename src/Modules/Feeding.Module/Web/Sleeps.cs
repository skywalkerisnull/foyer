using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>Sleeps by the day each ended, one under way counting up to now.</summary>
internal static class Sleeps
{
    public static DateOnly DayOf(this Household home, Sleep s) => home.UnderWay(s) ? home.Today : DateOnly.FromDateTime(home.Local(s.EndTime ?? s.StartTime));
    /// <summary>One never ended, from days ago, isn't still going.</summary>
    public static bool UnderWay(this Household home, Sleep s) => s.EndTime is null && home.MinutesSince(s.StartTime) <= 24 * 60;
    /// <summary>From its times, as the charts have it: the length kept beside them has been wrong.</summary>
    public static int Minutes(this Household home, Sleep s) => TooLong(s) ? 0 : s.EndTime is not null ? (int)Math.Max(0, Length(s).TotalMinutes) : home.UnderWay(s) ? home.MinutesSince(s.StartTime) : 0;
    /// <summary>Longer than a day, one of its times is wrong, so it isn't counted.</summary>
    public static bool TooLong(Sleep s) => s.EndTime is not null && Length(s) > TimeSpan.FromHours(24);
    /// <summary>How much of a day was slept: only what fell in it, by the time that passed, so a clock put forward or back in the night isn't sleep. Minutes that two sleeps both say were slept once. The timeline draws a day, so it counts one; everywhere else a sleep is whole, on the day it ended.</summary>
    public static int SleptOn(DateOnly day, TimeZoneInfo zone, IEnumerable<(DateTime Start, DateTime End)> sleeps)
    {
        var (until, over, slept) = (LocalTimes.StartOf(day, zone), LocalTimes.StartOf(day.AddDays(1), zone), TimeSpan.Zero);
        foreach (var (start, end) in sleeps.Where(s => s.End - s.Start <= TimeSpan.FromHours(24)).OrderBy(s => s.Start))
        {
            var (from, to) = (start > until ? start : until, end < over ? end : over);
            if (to <= from) continue;
            slept += to - from;
            until = to;
        }

        return (int)slept.TotalMinutes;
    }

    private static TimeSpan Length(Sleep s) => s.EndTime.ToDateTime() - s.StartTime.ToDateTime();
}
