using System.Security.Cryptography;
using System.Text;

namespace Prospera.Server.Feeds;

/// <summary>How a provider's id of a payment is kept: its name and a SHA-256, since some build theirs from an account number.</summary>
public static class FeedIds
{
    /// <summary>The longest a provider's own <see cref="FeedProviderInfo.Id"/> may be.</summary>
    public const int ProviderMax = 20;
    public const int Max = ProviderMax + 1 + 64;

    /// <summary>Null when the provider gave none.</summary>
    public static string? Of(string provider, string? id) => string.IsNullOrWhiteSpace(id) ? null : $"{provider}:{Print(id)}";

    /// <summary>For a row of no money that has no id of its own: the bank's notes are told apart by their day and what they say.</summary>
    public static string OfNote(string provider, DateOnly date, string words) => $"{provider}:{Print($"note {date:yyyy-MM-dd} {Transactions.MatchText.From(words)}")}";

    /// <summary>A SHA-256 in hex.</summary>
    public static string Print(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
