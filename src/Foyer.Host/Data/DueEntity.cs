namespace Foyer.Host.Data;

/// <summary>When a piece of a part's own work is next due (ADR-0030). It says which and when, and nothing of what.</summary>
public sealed class DueEntity
{
    public Guid Id { get; set; }
    /// <summary>Whose; null for the installation's own.</summary>
    public Guid? HouseholdId { get; set; }
    public required string Part { get; set; }
    public required string Job { get; set; }
    /// <summary>Clearing up: no change brings it forward.</summary>
    public bool Tidy { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>While a container has it. One that stops without a word leaves it to another from then.</summary>
    public DateTimeOffset? TakenUntil { get; set; }
    /// <summary>Goes up with every change that may matter to it, so whoever has it knows that it has to look again.</summary>
    public long Turn { get; set; }
    /// <summary>In a row.</summary>
    public int Failures { get; set; }
}
