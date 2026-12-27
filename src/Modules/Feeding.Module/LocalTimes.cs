using Feeding.Services;

namespace Feeding.Module;

/// <summary>Between the clock on the family's wall and the instants that are stored.</summary>
internal static class LocalTimes
{
    /// <summary>A zone by its IANA name.</summary>
    public static bool TryZone(string? name, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(name) || !TimeZoneInfo.TryFindSystemTimeZoneById(name, out var found) || !found.HasIanaId) return false;
        zone = found;
        return true;
    }

    /// <summary>
    /// The instant a wall clock read <paramref name="local"/>; false when the clocks skipped it. When they repeated it, it's still
    /// <paramref name="was"/> if that reads the same, else the first of the two.
    /// </summary>
    public static bool TryToUtc(DateTime local, TimeZoneInfo zone, DateTime? was, out DateTime utc)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        utc = default;
        if (zone.IsInvalidTime(local)) return false;
        if (!zone.IsAmbiguousTime(local))
        {
            utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
            return true;
        }

        var either = zone.GetAmbiguousTimeOffsets(local).Select(o => DateTime.SpecifyKind(local - o, DateTimeKind.Utc)).Order().ToList();
        utc = was is { } before && either.Contains(before) ? before : either[0];
        return true;
    }

    /// <summary>The same for something that has just happened: of a time that came twice, the last that has been by <paramref name="now"/>.</summary>
    public static bool TryToPast(DateTime local, TimeZoneInfo zone, DateTime now, out DateTime utc)
    {
        if (!TryToUtc(local, zone, null, out utc)) return false;
        if (!zone.IsAmbiguousTime(local)) return true;
        var last = zone.GetAmbiguousTimeOffsets(local).Select(o => DateTime.SpecifyKind(local - o, DateTimeKind.Utc)).Max();
        if (last <= now) utc = last;
        return true;
    }

    public static DateTime ToLocal(DateTime utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    public static DateOnly DayOf(DateTime utc, TimeZoneInfo zone) => DateOnly.FromDateTime(ToLocal(utc, zone));

    /// <summary>The first instant of a day. Some places' clocks skip midnight.</summary>
    public static DateTime StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        DateTime utc;
        while (!TryToUtc(local, zone, null, out utc)) local = local.AddMinutes(1);
        return utc;
    }
}

/// <summary>
/// What the shared services ask for the family's time. Today's app applies one offset to every date; this follows the zone, so a time
/// from the other side of a daylight saving change reads as it did then.
/// </summary>
internal sealed class ZonedSession : ITimezoneSessionService
{
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

    public string? TimezoneName => Zone.Id;
    public int? TimezoneOffsetMinutes => (int)Zone.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
    public bool IsTimezoneDetected => true;
    public bool IsUsingAestFallback => false;
    public void SetTimezone(string timezoneName, int offsetMinutes) => Zone = LocalTimes.TryZone(timezoneName, out var zone) ? zone : throw new ArgumentException("Not a time zone.", nameof(timezoneName));
    public DateTime ConvertUtcToUserLocal(DateTime utcDateTime) => DateTime.SpecifyKind(LocalTimes.ToLocal(utcDateTime, Zone), DateTimeKind.Local);
    public DateTime ConvertUserLocalToUtc(DateTime localDateTime) => LocalTimes.TryToUtc(localDateTime, Zone, null, out var utc) ? utc : throw new ArgumentException("The clocks skipped that time.", nameof(localDateTime));
    public string FormatUtcForUserDisplay(DateTime utcDateTime) => LocalTimes.ToLocal(utcDateTime, Zone).ToString("dd/MM/yyyy HH:mm", Invariant);
    public (string date, string time) ConvertUtcToSeparateUserLocal(DateTime utcDateTime)
    {
        var local = LocalTimes.ToLocal(utcDateTime, Zone);
        return (local.ToString("yyyy-MM-dd", Invariant), local.ToString("HH:mm", Invariant));
    }

    public DateTime ConvertSeparateUserLocalToUtc(string dateString, string timeString) =>
        ConvertUserLocalToUtc(DateTime.ParseExact($"{dateString} {timeString}", "yyyy-MM-dd HH:mm", Invariant));

    private static System.Globalization.CultureInfo Invariant => System.Globalization.CultureInfo.InvariantCulture;
}
