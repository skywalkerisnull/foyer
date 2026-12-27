using Feeding.Components.Shared.V4.Timeline;

namespace Feeding.Components.Shared.V4.Timeline;

/// <summary>
/// Tracks the timeline entries that should display the just-added affordance
/// (a soft accent → normal fade applied via the <c>.just-added</c> CSS class).
/// Wave 3B's <c>TimelineRow</c> doesn't currently accept a per-row flag, so the
/// page wraps each row in a class-bearing element and consults this tracker to
/// decide whether the class applies.
///
/// "Just added" = created within the last <see cref="WindowSeconds"/> seconds.
/// We use <see cref="TimelineEntry.When"/> as a proxy for "created" — for an
/// entry logged "now" the two timestamps line up; for backfilled history they
/// won't, so no fade fires. Matches the design's intent.
/// </summary>
public static class JustAddedTracker
{
    /// <summary>Fade window in seconds.</summary>
    public const int WindowSeconds = 8;

    /// <summary>True when the entry should currently render with <c>.just-added</c>.</summary>
    public static bool IsJustAdded(TimelineEntry entry)
        => IsJustAdded(entry, DateTime.UtcNow);

    // overload for tests
    internal static bool IsJustAdded(TimelineEntry entry, DateTime nowUtc)
    {
        if (entry.IsDeleted) return false;
        var ageSeconds = (nowUtc - entry.When).TotalSeconds;
        return ageSeconds >= 0 && ageSeconds <= WindowSeconds;
    }
}
