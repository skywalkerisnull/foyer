namespace Foyer.Host.Data;

/// <summary>
/// A home the household lives in, has lived in or is moving to (ADR-0027). Of the one they're in now, the place is as it was when it was written down: <c>weather_place</c> and the
/// settings say how it is, until the day they leave.
/// </summary>
public sealed class HomeEntity : PlaceFacts
{
    public Guid Id { get; set; }
    /// <summary>What they call it.</summary>
    public required string Name { get; set; }
    /// <summary>The clock it goes by there, as "Australia/Hobart". With the two moments below, this is which clock the home went by, and when.</summary>
    public required string Zone { get; set; }
    /// <summary>When they moved in. Null for the first, as nobody has said, and for one they haven't moved to.</summary>
    public DateTimeOffset? FromAt { get; set; }
    /// <summary>When they left. Null for the one they're in, and for one they haven't moved to.</summary>
    public DateTimeOffset? UntilAt { get; set; }
    /// <summary>When to ask next what its climate is, while they're only moving there. Null: it's known, or isn't to be asked.</summary>
    public DateTimeOffset? LookAt { get; set; }
    public bool HasPlace => Town.Length > 0;
}

/// <summary>A usual month at a home that isn't the one they're in.</summary>
public sealed class HomeMonthEntity : MonthFacts
{
    public Guid HomeId { get; set; }
}

/// <summary>From one home to the next. At most one is still to come; the latest that's done can be taken back for a while.</summary>
public sealed class MoveEntity
{
    public Guid Id { get; set; }
    public Guid FromHome { get; set; }
    public Guid ToHome { get; set; }
    /// <summary>The day they mean to.</summary>
    public DateOnly Day { get; set; }
    public Guid? PlannedBy { get; set; }
    public DateTimeOffset PlannedAt { get; set; }
    /// <summary>When it was all changed over. Null while it's to come, and again once that's taken back.</summary>
    public DateTimeOffset? SwitchedAt { get; set; }
    public Guid? SwitchedBy { get; set; }
    public DateTimeOffset? TakenBackAt { get; set; }
    public Guid? TakenBackBy { get; set; }
}

/// <summary>Something to do for a move, or someone to tell of it (ADR-0027). It goes with its move when that's called off.</summary>
public sealed class MovingJobEntity
{
    public Guid Id { get; set; }
    public Guid MoveId { get; set; }
    /// <summary>1 to do, 2 to tell.</summary>
    public short Kind { get; set; }
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>Which of those to start with it was, so it's offered once. Null for one of their own.</summary>
    public string? Key { get; set; }
    /// <summary>Days after the one they're moving, or before. It follows that day until somebody gives this one its own.</summary>
    public short? DaysFrom { get; set; }
    public DateOnly? Day { get; set; }
    public Guid? PersonId { get; set; }
    /// <summary>The part whose records its name came from. Only those who may open that see it. Empty for most.</summary>
    public string Part { get; set; } = "";
    public Guid? AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public Guid? DoneBy { get; set; }
}
