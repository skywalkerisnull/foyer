using Feeding.Services;

namespace Feeding.Helpers;

/// <summary>
/// Convenience extensions on <see cref="ITimezoneSessionService"/>.
///
/// The v4 UI repeatedly needs "the user's local now" and "the user's local
/// today" — for default dates on form inputs, for default meal pickers, for
/// timeline grouping, for the "Today" wall-clock label, etc.
///
/// Doing this through these extensions instead of <c>DateTime.Now</c> /
/// <c>DateTime.Today</c> keeps the AEST-fallback rule from CLAUDE.md intact
/// and stops production (which runs as UTC) producing UTC dates that the
/// user reads as their local times.
/// </summary>
public static class TimezoneHelperExtensions
{
    /// <summary>
    /// The current time as the user's wall clock sees it. Replaces
    /// <c>DateTime.Now</c> everywhere in the v4 UI.
    /// </summary>
    public static DateTime UserNow(this ITimezoneSessionService tz)
        => tz.ConvertUtcToUserLocal(DateTime.UtcNow);

    /// <summary>
    /// The user's local calendar date. Replaces <c>DateTime.Today</c> /
    /// <c>DateOnly.FromDateTime(DateTime.Today)</c> in the v4 UI.
    /// </summary>
    public static DateOnly UserToday(this ITimezoneSessionService tz)
        => DateOnly.FromDateTime(tz.UserNow());

    /// <summary>
    /// Convert a UTC instant to the user's local <see cref="DateOnly"/>.
    /// Use for grouping/comparing entries to a calendar day in the user's
    /// timezone (instead of <c>utc.ToLocalTime().Date</c> which uses the
    /// server's timezone).
    /// </summary>
    public static DateOnly ToUserDateOnly(this ITimezoneSessionService tz, DateTime utcDateTime)
        => DateOnly.FromDateTime(tz.ConvertUtcToUserLocal(utcDateTime));
}
