namespace Foyer.Host.Data;

/// <summary>One person's conversation with Lumen (ADR-0011). Nobody else's to read, adults included.</summary>
public sealed class LumenConversationEntity
{
    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    /// <summary>The part it was begun from; null for Home.</summary>
    public string? Part { get; set; }
    public required string Title { get; set; }
    public DateTimeOffset AskedAt { get; set; }
}

/// <summary>A question, or the finished answer to the one before it.</summary>
public sealed class LumenMessageEntity
{
    public long Id { get; set; }
    public Guid ConversationId { get; set; }
    public bool Question { get; set; }
    public required string Text { get; set; }
    /// <summary>For an answer, the names of the tools it used.</summary>
    public string[] LookedAt { get; set; } = [];
    /// <summary>The parts Lumen could look in when it was said, each with what was kept back for it ("mise:3F2A…"; only "mise" until that's known). It goes to a model again only under the same.</summary>
    public string[] Kept { get; set; } = [];
    /// <summary>For an answer, that it stopped at the longest it may be.</summary>
    public bool CutShort { get; set; }
    /// <summary>For a question that got no answer, why, in words for the person.</summary>
    public string? Problem { get; set; }
    /// <summary>For a question about something on a part's page, what that was ("Timeline, last 30 days"), and the records that went with it, word for word.</summary>
    public string? About { get; set; }
    public string? Seen { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>A change Lumen suggested. It's made when its person presses it, once.</summary>
public sealed class LumenDraftEntity
{
    public const short Waiting = 1, Done = 2, Failed = 3, PutAside = 4, OutOfDate = 5, Running = 6;

    public Guid Id { get; set; }
    /// <summary>The answer it's in.</summary>
    public long MessageId { get; set; }
    /// <summary>Where it comes among the answer's others.</summary>
    public short Place { get; set; }
    public required string Part { get; set; }
    public required string Tool { get; set; }
    /// <summary>What the tool is called with, as JSON; gone once it isn't waiting.</summary>
    public string? Arguments { get; set; }
    /// <summary>The calls that named what it's about, as JSON, to make again before it's done; gone with the arguments.</summary>
    public string? Lookups { get; set; }
    public required string Says { get; set; }
    /// <summary>For one that's out of date because what it's about has changed: the draft that took its place.</summary>
    public Guid? Instead { get; set; }
    public short State { get; set; } = Waiting;
    public string? Problem { get; set; }
    public DateTimeOffset RunsOutAt { get; set; }
}

/// <summary>What one person has used in one day of their own. Kept apart from conversations, so deleting one gives nothing back.</summary>
public sealed class LumenUseEntity
{
    public Guid PersonId { get; set; }
    public DateOnly Day { get; set; }
    public int Answers { get; set; }
    public long TokensSent { get; set; }
    public long TokensWritten { get; set; }
}

/// <summary>How often a part's use of a model was asked for in one of the household's days, by everyone together (ADR-0013). Its id is kept as it was, whatever parts there are now.</summary>
public sealed class ModelUseEntity
{
    public required string Use { get; set; }
    public DateOnly Day { get; set; }
    public int Asked { get; set; }
}
