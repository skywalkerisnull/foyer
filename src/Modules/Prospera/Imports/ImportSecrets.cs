using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Imports;

/// <summary>
/// Keeps account numbers out of the database: a draft's file is encrypted, and a number is only remembered as an HMAC whose key
/// is itself encrypted. Both lean on the app's Data Protection keys, which are kept apart from the database.
/// </summary>
public sealed class ImportSecrets(ProsperaDbContext db, IDataProtectionProvider protection)
{
    // How Data Protection's payloads start. A draft held from before they were protected doesn't.
    private static readonly byte[] Protected = [0x09, 0xF0, 0xC9, 0xF0];

    private readonly IDataProtector files = protection.CreateProtector("Prospera.ImportDraft");
    private readonly IDataProtector keys = protection.CreateProtector("Prospera.AccountNumberKey");
    private (int Id, byte[] Secret)? key;

    public byte[] Protect(byte[] content) => files.Protect(content);

    /// <summary>Null when the keys that protected it are gone.</summary>
    public byte[]? Open(byte[] stored)
    {
        if (!stored.AsSpan().StartsWith(Protected)) return stored;
        try
        {
            return files.Unprotect(stored);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The fingerprints of what a file gives in full; both null when it gives no whole number.</summary>
    public async Task<(string? Number, string? Bsb)> PrintsAsync(FileAccount account, CancellationToken ct)
    {
        if (account.Number is null) return (null, null);
        var secret = (await KeyAsync(ct)).Secret;
        return (Print(secret, "number:" + account.Number), account.Bsb is null ? null : Print(secret, "bsb:" + account.Bsb));
    }

    /// <summary>The fingerprint of a broker's account number. It is never that of a bank account with the same digits.</summary>
    public async Task<string> BrokerPrintAsync(string number, CancellationToken ct) => Print((await KeyAsync(ct)).Secret, "broker:" + number);

    /// <summary>What bank feeds make their prints with: the same key.</summary>
    internal async Task<Feeds.FeedPrints> FeedPrintsAsync(CancellationToken ct) => await KeyAsync(ct) is var (id, secret) ? new(id, secret) : throw new InvalidOperationException();

    private static string Print(byte[] secret, string text) => Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));

    /// <summary>The id of the key this server's fingerprints are made with.</summary>
    public async Task<int> KeyIdAsync(CancellationToken ct) => (await KeyAsync(ct)).Id;

    /// <summary>The remembered numbers this server can compare: those made with its own key.</summary>
    public async Task<List<AccountNumberEntity>> NumbersAsync(CancellationToken ct)
    {
        var id = await KeyIdAsync(ct);
        return await db.AccountNumbers.AsNoTracking().Where(n => n.KeyId == id).ToListAsync(ct);
    }

    private async Task<(int Id, byte[] Secret)> KeyAsync(CancellationToken ct)
    {
        if (key is { } known) return known;
        var (found, next) = await FindKeyAsync(ct);
        if (found is null)
        {
            // None yet, or only ones made under other Data Protection keys, which are left alone: whoever has those may still use them.
            var made = keys.Protect(RandomNumberGenerator.GetBytes(32));
            // Another upload may have made it meanwhile: that one stands.
            await db.Database.ExecuteSqlAsync($"INSERT INTO account_number_keys (id, protected_key) VALUES ({next}, {made}) ON CONFLICT (id) DO NOTHING", ct);
            found = (await FindKeyAsync(ct)).Found ?? throw new InvalidOperationException("No account number key could be made.");
        }

        return (key = found).Value;
    }

    private async Task<((int Id, byte[] Secret)? Found, int Next)> FindKeyAsync(CancellationToken ct)
    {
        var stored = await db.AccountNumberKeys.AsNoTracking().OrderByDescending(k => k.Id).ToListAsync(ct);
        foreach (var each in stored)
        {
            try
            {
                return ((each.Id, keys.Unprotect(each.ProtectedKey)), 0);
            }
            catch (CryptographicException)
            {
                // Made under other Data Protection keys.
            }
        }

        return (null, stored.Count == 0 ? 1 : stored[0].Id + 1);
    }
}
