using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Prospera.Server.Feeds;

/// <summary>
/// Protects what somebody typed to connect a feed, with Foyer's Data Protection keys, which are not in the database. Each lot is bound to its connection: put on another's row it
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

    /// <summary>A provider's id of a bank or an account, which is only opened to ask by.</summary>
    public byte[] ProtectRef(Guid connection, string id) => Refs(connection).Protect(System.Text.Encoding.UTF8.GetBytes(id));

    /// <summary>Throws <see cref="FeedTrouble.KeyLost"/> as <see cref="Open"/> does: the next list, with a key typed again, writes it anew.</summary>
    public string OpenRef(Guid connection, byte[] stored)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(Refs(connection).Unprotect(stored));
        }
        catch (CryptographicException)
        {
            throw new FeedException(FeedTrouble.KeyLost);
        }
    }

    private IDataProtector Refs(Guid connection) => protection.CreateProtector("Prospera.FeedRef", connection.ToString("N"));

    private IDataProtector For(Guid connection) => protection.CreateProtector(Purpose, connection.ToString("N"));
}
