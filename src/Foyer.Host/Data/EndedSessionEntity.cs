namespace Foyer.Host.Data;

/// <summary>A session of one of Foyer's own accounts that was ended before its time (ADR-0029). Every container asks for these, as only the front can read the accounts.</summary>
public sealed class EndedSessionEntity
{
    /// <summary>What a token calls it: "sid".</summary>
    public Guid Id { get; set; }
    /// <summary>From then on nothing that was given under it is good any more by itself, so nobody needs to be told.</summary>
    public DateTimeOffset EndsAt { get; set; }
}
