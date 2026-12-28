namespace Foyer.Host.Data;

/// <summary>Something a part told one person, on their list until they've opened it, it's withdrawn or its time is up. Whether they've cleared it is in <see cref="ClearedAttentionEntity"/>.</summary>
public sealed class NoticeEntity
{
    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    public required string Part { get; set; }
    /// <summary>The kind's name within the part.</summary>
    public required string Kind { get; set; }
    /// <summary>The next with the same one takes its place.</summary>
    public required string Tag { get; set; }
    /// <summary>Which it is, as in <see cref="ClearedAttentionEntity.Item"/>.</summary>
    public required string Item { get; set; }
    /// <summary>The part's own name for what it's about: ids, never words.</summary>
    public string? About { get; set; }
    public string? Occasion { get; set; }
    /// <summary>Its title, body and path, closed (<see cref="Infrastructure.KeptWords"/>).</summary>
    public required string Words { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset Until { get; set; }
}

/// <summary>What someone did with a thing, waiting for its part to be told. Gone once it has been.</summary>
public sealed class HeardBackEntity
{
    public Guid Id { get; set; }
    /// <summary>The order they happened in.</summary>
    public long Turn { get; set; }
    public Guid PersonId { get; set; }
    public required string Part { get; set; }
    /// <summary>A <see cref="Did"/>.</summary>
    public short What { get; set; }
    public string? Kind { get; set; }
    public required string About { get; set; }
    public string Occasion { get; set; } = "";
    public DateTimeOffset At { get; set; }
    /// <summary>How often the part has failed at it.</summary>
    public int Tries { get; set; }
    public DateTimeOffset NextAt { get; set; }
}
