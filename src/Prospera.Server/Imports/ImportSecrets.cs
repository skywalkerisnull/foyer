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
    private byte[]? key;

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
        var secret = await KeyAsync(ct);
        string Print(string text) => Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));
        return (Print("number:" + account.Number), account.Bsb is null ? null : Print("bsb:" + account.Bsb));
    }

    private async Task<byte[]> KeyAsync(CancellationToken ct)
    {
        if (key is not null) return key;
        var stored = await db.AccountNumberKeys.AsNoTracking().SingleOrDefaultAsync(ct);
        if (stored is not null)
        {
            try
            {
                return key = keys.Unprotect(stored.ProtectedKey);
            }
            catch (CryptographicException)
            {
                // The Data Protection keys were lost: nothing remembered with the old key can be found again.
                await db.AccountNumbers.ExecuteDeleteAsync(ct);
                await db.AccountNumberKeys.ExecuteDeleteAsync(ct);
            }
        }

        var fresh = keys.Protect(RandomNumberGenerator.GetBytes(32));
        // Another upload may have made it meanwhile: that one stands.
        await db.Database.ExecuteSqlAsync($"INSERT INTO account_number_keys (id, protected_key) VALUES (1, {fresh}) ON CONFLICT (id) DO NOTHING", ct);
        return key = keys.Unprotect((await db.AccountNumberKeys.AsNoTracking().SingleAsync(ct)).ProtectedKey);
    }
}
