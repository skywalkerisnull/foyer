namespace Foyer.Host.Data;

/// <summary>Something one person took off their own "Needs a look". It says nothing about whether it's done.</summary>
public sealed class ClearedAttentionEntity
{
    public Guid PersonId { get; set; }
    /// <summary>The part it's from: only that part's answer can say it's gone.</summary>
    public required string Part { get; set; }
    /// <summary>A hash of which it is and which time round. Never what it says.</summary>
    public required string Item { get; set; }
    public DateTimeOffset At { get; set; }
}
