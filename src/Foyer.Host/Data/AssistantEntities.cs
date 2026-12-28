namespace Foyer.Host.Data;

/// <summary>What one person has let one assistant do in one part (ADR-0006).</summary>
public sealed class AssistantGrantEntity
{
    public Guid PersonId { get; set; }
    /// <summary>Its client id.</summary>
    public required string Assistant { get; set; }
    /// <summary>A part's id, or "home" or "weather" for what's Foyer's own.</summary>
    public required string Part { get; set; }
    public bool MayChange { get; set; }
    /// <summary>Null: until it's taken back.</summary>
    public DateTimeOffset? Until { get; set; }
    public DateTimeOffset GivenAt { get; set; }
}

/// <summary>Something an assistant is waiting for its person to answer: access to a part, or one call that asks first.</summary>
public sealed class AssistantAskEntity
{
    public const short Waiting = 1, Yes = 2, No = 3, Done = 4, Failed = 5;

    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    public required string Assistant { get; set; }
    public required string Part { get; set; }
    public bool Change { get; set; }
    /// <summary>The held call's tool; null when it's access that's asked for.</summary>
    public string? Tool { get; set; }
    /// <summary>The held call's arguments, encrypted; gone once it has run.</summary>
    public string? Arguments { get; set; }
    /// <summary>What it would do, in words for the person, encrypted; gone with them.</summary>
    public string? Says { get; set; }
    public short State { get; set; } = Waiting;
    public DateTimeOffset AskedAt { get; set; }
    public DateTimeOffset RunsOutAt { get; set; }
}

/// <summary>One thing an assistant did or was refused. Never what was in it.</summary>
public sealed class AssistantActEntity
{
    public const short Done = 1, Failed = 2, Refused = 3, Held = 4;

    public long Id { get; set; }
    public Guid PersonId { get; set; }
    public required string Assistant { get; set; }
    public required string Part { get; set; }
    public required string Tool { get; set; }
    /// <summary>It only looked, and was let: what a page can leave out.</summary>
    public bool Looked { get; set; }
    public short Outcome { get; set; }
    public DateTimeOffset At { get; set; }
}
