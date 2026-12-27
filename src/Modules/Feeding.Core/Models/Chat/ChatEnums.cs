namespace Feeding.Models.Chat;

/// <summary>Role of a chat message (stored as a string in the DB).</summary>
public enum ChatRole
{
    System,
    User,
    Assistant,
    Tool,
}

/// <summary>
/// Where a Lumen conversation was opened from — drives the source-attribution
/// chip and the Lumen-log card. Stored as a string. See
/// docs/features/lumen-entry-points-and-handoffs.md.
/// </summary>
public enum LumenSourceKind
{
    General,
    Chart,
    Today,
    TimelineDay,
    TimelineRange,
    Proactive,
}
