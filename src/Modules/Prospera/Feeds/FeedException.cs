namespace Prospera.Server.Feeds;

/// <summary>What can be wrong with a feed, in Prospera's own kinds. The names are stored.</summary>
public enum FeedTrouble
{
    /// <summary>It isn't answering, or has had too many calls. Nobody has to do anything.</summary>
    TryLater,
    /// <summary>The key isn't good any more, or never was.</summary>
    KeyRefused,
    /// <summary>The key is good, but not for reading banks.</summary>
    KeyTooWeak,
    /// <summary>Somebody has to approve the bank again.</summary>
    ApprovalNeeded,
    /// <summary>The account isn't there under the id it had.</summary>
    AccountGone,
    /// <summary>This provider, or this bank through it, doesn't give what was asked for.</summary>
    NotSupported,
    /// <summary>An answer that isn't what the provider's documentation says. Nothing of it is used.</summary>
    NotUnderstood,
    /// <summary>What was typed can't be opened, since the keys that protected it are gone.</summary>
    KeyLost,
}

/// <summary>
/// A provider couldn't answer. It says what kind of trouble that is and nothing of what the provider said, nor what lay behind it: either could hold an account's number, a payment or a key, and
/// this may be logged.
/// </summary>
/// <param name="trouble">The kind.</param>
/// <param name="after">How long to leave it alone, when the provider said so.</param>
/// <param name="fixAt">Where to put it right, when the provider said so and it is an address of its own.</param>
public sealed class FeedException(FeedTrouble trouble, TimeSpan? after = null, Uri? fixAt = null) : Exception($"The bank feed's provider: {trouble}.")
{
    public FeedTrouble Trouble => trouble;
    public TimeSpan? After => after;
    public Uri? FixAt => fixAt;
}

internal static class FeedTroubles
{
    /// <summary>Whether nothing will be right until somebody has done something, so that nothing more is asked of the provider meanwhile.</summary>
    public static bool NeedsPerson(this FeedTrouble trouble) => trouble is FeedTrouble.KeyRefused or FeedTrouble.KeyTooWeak or FeedTrouble.KeyLost or FeedTrouble.ApprovalNeeded;

    /// <summary>Whether what was typed has to be typed again.</summary>
    public static bool NeedsKey(this FeedTrouble trouble) => trouble is FeedTrouble.KeyRefused or FeedTrouble.KeyTooWeak or FeedTrouble.KeyLost;
}
