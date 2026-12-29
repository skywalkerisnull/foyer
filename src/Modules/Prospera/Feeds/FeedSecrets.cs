using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Prospera.Server.Feeds;

/// <summary>
/// Protects what somebody typed to connect a feed, with the app's Data Protection keys, which aren't in the database or its backup. Each lot is bound to its connection: put on another's row it
/// opens nothing. Only a round that is about to ask the provider opens it.
/// </summary>
public sealed class FeedSecrets(IDataProtectionProvider protection)
{
    private const string Purpose = "Prospera.FeedKey";

    public byte[] Protect(Guid connection, IReadOnlyDictionary<string, string> values) => For(connection).Protect(JsonSerializer.SerializeToUtf8Bytes(values));

    /// <summary>Throws <see cref="FeedTrouble.KeyLost"/> when there is nothing that can be opened: the keys that protected it are gone, or it was taken away on purpose.</summary>
    public IReadOnlyDictionary<string, string> Open(Guid connection, byte[]? stored)
    {
        try
        {
            if (stored is not null && JsonSerializer.Deserialize<Dictionary<string, string>>(For(connection).Unprotect(stored)) is { } values) return values;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            // What it says is no help to whoever has to type the key again.
        }

        throw new FeedException(FeedTrouble.KeyLost);
    }

    private IDataProtector For(Guid connection) => protection.CreateProtector(Purpose, connection.ToString("N"));
}
