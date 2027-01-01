namespace Foyer.Host.Data;

/// <summary>An outside service that's connected, for the household or for one person.</summary>
public sealed class ConnectionEntity
{
    public const short Working = 1, Failing = 2, NeedsAgain = 3;

    public Guid Id { get; set; }
    /// <summary>"home-assistant", "microsoft-365", "google".</summary>
    public required string Service { get; set; }
    /// <summary>Null when it's the household's.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>What it's connected to, for people: an account's name, or the house's in Home Assistant.</summary>
    public required string Account { get; set; }
    public string? Address { get; set; }
    /// <summary>A token, encrypted with Foyer's keys. Never shown, logged or given to a page.</summary>
    public required string Secret { get; set; }
    public short State { get; set; }
    public DateTimeOffset ConnectedAt { get; set; }
    public DateTimeOffset? WorkedAt { get; set; }
}
