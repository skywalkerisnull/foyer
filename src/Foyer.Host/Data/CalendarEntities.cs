namespace Foyer.Host.Data;

/// <summary>One of someone's own calendars, and how much of it they share.</summary>
public sealed class CalendarEntity
{
    public const short NotShared = 1, Busy = 2, Full = 3;

    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    /// <summary>What it's called by the service it's from.</summary>
    public required string SourceId { get; set; }
    public required string Name { get; set; }
    /// <summary>The one they'd call theirs: listed first.</summary>
    public bool IsMain { get; set; }
    public short Sharing { get; set; }
    /// <summary>Whether it was there when last asked. One that wasn't keeps its owner's choice, for when it's back, and nothing else.</summary>
    public bool IsListed { get; set; }
    /// <summary>Null until it has been read as it's shared now.</summary>
    public DateTimeOffset? ReadAt { get; set; }
    /// <summary>Encrypted, for one added by its address on the web: whoever has the address can often read it. Null for a connected service's.</summary>
    public string? Address { get; set; }
    /// <summary>Why it couldn't be read the last time, for its owner.</summary>
    public string? Problem { get; set; }
}

/// <summary>Something in a calendar, holding only what its owner shares.</summary>
public sealed class CalendarEventEntity
{
    public Guid Id { get; set; }
    public Guid CalendarId { get; set; }
    /// <summary>For one that lasts all day, midnight UTC of its first day and of the day after its last, wherever the home is.</summary>
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public bool AllDay { get; set; }
    /// <summary>Null when all that's shared is that they're busy.</summary>
    public string? Title { get; set; }
    public string? Place { get; set; }
}
