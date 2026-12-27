namespace Foyer.Host.Data;

/// <summary>One setting: what's been chosen, if anything has, and what holds when nothing is.</summary>
public sealed class SettingEntity
{
    public required string Id { get; set; }
    public string? Value { get; set; }
    /// <summary>As the container that has the part last said, from its own configuration.</summary>
    public string? Usual { get; set; }
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
}
