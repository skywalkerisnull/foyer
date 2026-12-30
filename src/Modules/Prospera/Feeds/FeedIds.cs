using System.Security.Cryptography;
using System.Text;

namespace Prospera.Server.Feeds;

/// <summary>
/// A provider's id of a payment as it goes from the provider's client: its name and a SHA-256, since some build theirs from an account number. What is kept is made of that with a key
/// (<see cref="FeedPrints"/>).
/// </summary>
public static class FeedIds
{
    /// <summary>The longest a provider's own <see cref="FeedProviderInfo.Id"/> may be.</summary>
    public const int ProviderMax = 20;
    /// <summary>With the number of the key it is made with.</summary>
    public const int Max = ProviderMax + 1 + 10 + 1 + 64;

    /// <summary>Null when the provider gave none.</summary>
    public static string? Of(string provider, string? id) => string.IsNullOrWhiteSpace(id) ? null : $"{provider}:{Print(id)}";

    /// <summary>For a row of no money that has no id of its own: the bank's notes are told apart by their day and what they say.</summary>
    public static string OfNote(string provider, DateOnly date, string words) => $"{provider}:{Print($"note {date:yyyy-MM-dd} {Transactions.MatchText.From(words)}")}";

    /// <summary>A SHA-256 in hex.</summary>
    public static string Print(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>
/// Prints that nobody can make from an id or an account number without the home's own key, which is that of the account numbers (<see cref="Imports.ImportSecrets"/>). The key's number goes with a
/// provider's name. So when the keys were lost and there is another, what the old one made reads as another provider's: payments are found by their day, amount and words, and are never fetched twice for it.
/// </summary>
internal sealed class FeedPrints(int keyId, byte[] secret)
{
    public string Of(string text) => Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes("feed:" + text)));

    /// <summary>The name that a provider's ids begin with, before the colon.</summary>
    public string Provider(string provider) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{provider}.{keyId}");

    /// <summary>An answer with everything in it that goes by an id made with the key.</summary>
    public FeedRead Of(FeedRead read) => read with { Rows = [.. read.Rows.Select(r => r with { Id = Id(r.Id) })], Unread = read.Unread is null ? null : [.. read.Unread.Select(Of)] };

    /// <summary>What a payment says, to know it by when its id is another one.</summary>
    public string Words(string matchText) => Of("words " + matchText);

    /// <summary>One id.</summary>
    public string Id(string id)
    {
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        return $"{Provider(id[..colon])}:{Of(id[(colon + 1)..])}";
    }
}
