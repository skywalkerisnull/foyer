namespace Foyer.Host.Data;

/// <summary>What an adult said of one step of setting up (ADR-0026). Nothing of what was answered: that's where it's used.</summary>
public sealed class SetupStepEntity
{
    /// <summary>"home.apps", "mise.starters".</summary>
    public required string Id { get; set; }
    /// <summary>1 it's right, 2 not for us.</summary>
    public short State { get; set; }
    /// <summary>Null when it was worked out as Foyer gained setup, or when they've been removed since.</summary>
    public Guid? PersonId { get; set; }
    public DateTimeOffset At { get; set; }
}
