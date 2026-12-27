using Feeding.Services;

namespace Feeding.Components.Shared.V4.Timeline;

/// <summary>
/// A bucket of timeline entries belonging to the same calendar day, used by
/// every v4 timeline view (ListView, RibbonView, LanesView).
/// </summary>
/// <param name="Day">
/// The day's start instant in the user's local calendar. The grouping done by
/// <see cref="TimelineGrouping"/> uses <see cref="ITimezoneSessionService"/>
/// to bucket entries by the user's wall-clock date (rather than the server's),
/// so an AEST caregiver and a UTC production host agree on "today".
/// </param>
/// <param name="Items">All entries that fall on this day, newest first.</param>
public sealed record DayGroup(DateTime Day, List<TimelineEntry> Items);

/// <summary>
/// Shared helpers for converting a flat <see cref="TimelineEntry"/> list into
/// day-grouped buckets and for positioning entries on a 24h ribbon/lane.
///
/// These were previously static helpers that called <c>DateTime.ToLocalTime()</c>,
/// which uses the server's timezone — wrong in production (UTC). They now take
/// an <see cref="ITimezoneSessionService"/> so the user's wall-clock timezone
/// drives the grouping/positioning.
/// </summary>
public static class TimelineGrouping
{
    /// <summary>
    /// Buckets entries by the user-local date of <see cref="TimelineEntry.When"/>.
    /// </summary>
    public static List<DayGroup> GroupByDay(IEnumerable<TimelineEntry> entries, ITimezoneSessionService tz)
    {
        return entries
            .GroupBy(e => tz.ConvertUtcToUserLocal(e.When).Date)
            .OrderByDescending(g => g.Key)
            .Select(g => new DayGroup(
                DateTime.SpecifyKind(g.Key, DateTimeKind.Local),
                g.OrderByDescending(e => e.When).ToList()))
            .ToList();
    }

    /// <summary>
    /// Returns the entry's position within its 24h day as a percentage 0..100,
    /// computed against the user's local timezone.
    /// </summary>
    public static double PctOfDay(DateTime ts, DateTime dayStart, ITimezoneSessionService tz)
    {
        var local = ts.Kind == DateTimeKind.Utc ? tz.ConvertUtcToUserLocal(ts) : ts;
        var anchor = dayStart.Kind == DateTimeKind.Utc ? tz.ConvertUtcToUserLocal(dayStart) : dayStart;
        var minutes = (local - anchor).TotalMinutes;
        var pct = minutes / 1440.0 * 100.0;
        if (pct < 0) return 0;
        if (pct > 100) return 100;
        return pct;
    }
}
