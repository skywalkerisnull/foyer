namespace Feeding.Components.Shared.V4.Timeline;

/// <summary>
/// The kind of underlying domain entity a <see cref="TimelineEntry"/> wraps.
/// Wave 4 will refine this; for now it is the minimum needed for the
/// polymorphic v4 DetailSheet to render the correct type-specific form.
/// </summary>
public enum TimelineEntryType
{
    Feed,
    Nappy,
    Sleep,
    Solids,
    /// <summary>
    /// A logged Meal — single row covering N component foods. The component
    /// SolidFoodLog rows are excluded from the timeline (they live under
    /// this entry's Payload as MealLog.ComponentLogs).
    /// </summary>
    Meal,
    Med,
    Measurement,
    Reaction,
    /// <summary>A generic logged event — a first, injury, medical event or note (BabyEvent).</summary>
    Event
}

/// <summary>
/// Thin wrapper over a domain entity surfaced on the v4 timeline. Carries the
/// minimum metadata (type, id, sort key, soft-delete state) plus the original
/// payload so a single <c>DetailSheet</c> can dispatch to the right form.
/// </summary>
/// <param name="Type">The discriminator used to route in DetailSheet.</param>
/// <param name="EntityId">Primary key of the underlying entity.</param>
/// <param name="When">
/// Sort/display timestamp (UTC). For sleep entries this should be EndTime
/// (or StartTime if the session is ongoing) — the most-recent boundary.
/// </param>
/// <param name="Payload">
/// The underlying entity instance — typed as <see cref="object"/> here so
/// the wrapper is universal. Consumers must pattern-match by <see cref="Type"/>.
/// Acceptable concrete types:
///   FeedingEntry, SleepSession, SolidFoodLog, MedicationDose,
///   BaseMeasurement (or any subclass), FoodReaction.
/// </param>
/// <param name="IsDeleted">Mirror of the entity's soft-delete flag.</param>
/// <param name="DeletedAt">Mirror of the entity's soft-delete timestamp.</param>
/// <param name="SiblingPayloads">
/// Optional list of additional payloads grouped under this single visual
/// row. Today this is used by the RecentCard to collapse several
/// SolidFoodLog rows that share <c>LoggedAt</c> + <c>MealType</c> into one
/// "Dinner · Carrot, Lentils" line — Payload stays as the first sibling
/// (so DetailSheet's edit/delete path works on at least one of them) and
/// the rest live here for the label helper to render. Null when there is
/// no grouping.
/// </param>
public sealed record TimelineEntry(
    TimelineEntryType Type,
    int EntityId,
    DateTime When,
    object Payload,
    bool IsDeleted = false,
    DateTime? DeletedAt = null,
    IReadOnlyList<object>? SiblingPayloads = null);
