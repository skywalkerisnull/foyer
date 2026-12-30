namespace Foyer.Host.Data;

/// <summary>A browser somebody stays signed in on. Its cookie names this row and never holds what's in <see cref="Tokens"/> that lasts.</summary>
public sealed class KeptSignInEntity
{
    public Guid Id { get; set; }
    /// <summary>Whose, as the provider names them.</summary>
    public required string Subject { get; set; }
    /// <summary>The provider's tokens, encrypted with Foyer's keys. Never shown or logged.</summary>
    public required string Tokens { get; set; }
    /// <summary>From when the provider is asked again.</summary>
    public DateTimeOffset AskAt { get; set; }
    /// <summary>Until when what it last said may be gone by, should it not answer.</summary>
    public DateTimeOffset GoodUntil { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>To within the hour or so between two questions.</summary>
    public DateTimeOffset UsedAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
}
