using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Accounts;

/// <summary>
/// Where ASP.NET Core Identity keeps an account and its ways in. Identity checks the passkeys, the passwords and the apps' codes; this only reads and writes, and puts two things right that Identity's own
/// store does otherwise: an authenticator app's secret is encrypted, and recovery codes are hashed (ADR-0029).
/// </summary>
internal sealed class AccountStore(AccountsDbContext db, IDataProtectionProvider keys, IPasswordHasher<Account> hasher, TimeProvider clock, ILogger<AccountStore> log)
    : IUserPasswordStore<Account>, IUserPasskeyStore<Account>, IUserAuthenticatorKeyStore<Account>, IUserTwoFactorRecoveryCodeStore<Account>
{
    private static readonly IdentityErrorDescriber Errors = new();
    private readonly IDataProtector protector = keys.CreateProtector("foyer.accounts.authenticator-key.v1");

    public Task<string> GetUserIdAsync(Account user, CancellationToken ct) => Task.FromResult(user.Id.ToString());
    public Task<string?> GetUserNameAsync(Account user, CancellationToken ct) => Task.FromResult(user.Username);
    public Task<string?> GetNormalizedUserNameAsync(Account user, CancellationToken ct) => Task.FromResult(user.UsernameKey);
    public Task SetUserNameAsync(Account user, string? userName, CancellationToken ct) => Done(() => user.Username = userName);
    public Task SetNormalizedUserNameAsync(Account user, string? normalizedName, CancellationToken ct) => Done(() => user.UsernameKey = normalizedName);

    public async Task<Account?> FindByIdAsync(string userId, CancellationToken ct) => Guid.TryParse(userId, out var id) ? await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct) : null;
    public Task<Account?> FindByNameAsync(string normalizedUserName, CancellationToken ct) => db.Accounts.FirstOrDefaultAsync(a => a.UsernameKey == normalizedUserName, ct);

    public Task<IdentityResult> CreateAsync(Account user, CancellationToken ct)
    {
        db.Accounts.Add(user);
        return SaveAsync(user, ct);
    }

    public Task<IdentityResult> UpdateAsync(Account user, CancellationToken ct)
    {
        // Nothing of one that was only looked at would be saved, and a new password would be called done while the old one still worked.
        if (db.Entry(user).State == EntityState.Detached) throw new InvalidOperationException("This account was only looked at. Find it again to change it.");
        // Only for a change to the account itself: two devices signing in at once don't get in each other's way.
        if (db.Entry(user).State == EntityState.Modified) user.Version++;
        return SaveAsync(user, ct);
    }

    public Task<IdentityResult> DeleteAsync(Account user, CancellationToken ct)
    {
        db.Accounts.Remove(user);
        return SaveAsync(user, ct);
    }

    private async Task<IdentityResult> SaveAsync(Account user, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return IdentityResult.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return IdentityResult.Failed(Errors.ConcurrencyFailure());
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } why)
        {
            db.ChangeTracker.Clear();
            return IdentityResult.Failed(why.TableName == "accounts" ? Errors.DuplicateUserName(user.Username ?? "") : Errors.DefaultError());
        }
    }

    public Task SetPasswordHashAsync(Account user, string? passwordHash, CancellationToken ct) => Done(() => user.PasswordHash = passwordHash);
    public Task<string?> GetPasswordHashAsync(Account user, CancellationToken ct) => Task.FromResult(user.PasswordHash);
    public Task<bool> HasPasswordAsync(Account user, CancellationToken ct) => Task.FromResult(user.PasswordHash is not null);

    // Passkeys

    public async Task AddOrUpdatePasskeyAsync(Account user, UserPasskeyInfo passkey, CancellationToken ct)
    {
        if (await db.Passkeys.FirstOrDefaultAsync(p => p.Id == passkey.CredentialId && p.AccountId == user.Id, ct) is { } kept)
        {
            (kept.Name, kept.SignCount, kept.BackedUp, kept.UserVerified) = (passkey.Name, passkey.SignCount, passkey.IsBackedUp, passkey.IsUserVerified);
            return;
        }

        db.Passkeys.Add(new PasskeyEntity
        {
            Id = passkey.CredentialId, AccountId = user.Id, PublicKey = passkey.PublicKey, Name = passkey.Name, Aaguid = passkey.Aaguid, SignCount = passkey.SignCount, Transports = passkey.Transports,
            UserVerified = passkey.IsUserVerified, BackupEligible = passkey.IsBackupEligible, BackedUp = passkey.IsBackedUp, AttestationObject = passkey.AttestationObject, ClientData = passkey.ClientDataJson,
            MadeAt = clock.GetUtcNow(),
        });
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(Account user, CancellationToken ct) =>
        [.. (await db.Passkeys.AsNoTracking().Where(p => p.AccountId == user.Id).OrderBy(p => p.MadeAt).ToListAsync(ct)).Select(Told)];

    public Task<Account?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken ct) => db.Accounts.FirstOrDefaultAsync(a => db.Passkeys.Any(p => p.Id == credentialId && p.AccountId == a.Id), ct);

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(Account user, byte[] credentialId, CancellationToken ct) =>
        await db.Passkeys.AsNoTracking().FirstOrDefaultAsync(p => p.Id == credentialId && p.AccountId == user.Id, ct) is { } kept ? Told(kept) : null;

    public Task RemovePasskeyAsync(Account user, byte[] credentialId, CancellationToken ct) => db.Passkeys.Where(p => p.Id == credentialId && p.AccountId == user.Id).ExecuteDeleteAsync(ct);

    private static UserPasskeyInfo Told(PasskeyEntity p) =>
        new(p.Id, p.PublicKey, p.MadeAt, (uint)p.SignCount, p.Transports, p.UserVerified, p.BackupEligible, p.BackedUp, p.AttestationObject, p.ClientData) { Name = p.Name, Aaguid = p.Aaguid };

    // The authenticator app

    public async Task SetAuthenticatorKeyAsync(Account user, string key, CancellationToken ct)
    {
        var (closed, now) = (Protector(user).Protect(key), clock.GetUtcNow());
        if (await db.AuthenticatorKeys.FirstOrDefaultAsync(k => k.AccountId == user.Id, ct) is { } kept) (kept.Secret, kept.MadeAt) = (closed, now);
        else db.AuthenticatorKeys.Add(new AuthenticatorKeyEntity { AccountId = user.Id, Secret = closed, MadeAt = now });
    }

    public async Task<string?> GetAuthenticatorKeyAsync(Account user, CancellationToken ct)
    {
        if (await db.AuthenticatorKeys.FirstOrDefaultAsync(k => k.AccountId == user.Id, ct) is not { } kept) return null;
        try
        {
            return Protector(user).Unprotect(kept.Secret);
        }
        catch (CryptographicException)
        {
            // Foyer's keys aren't those it was closed with: a database put back without them. The app has to be set up again.
            log.LogWarning("An authenticator app's secret can't be read with the keys Foyer has now.");
            return null;
        }
    }

    /// <summary>For this account alone: moved to another's row, it's good for nothing.</summary>
    private IDataProtector Protector(Account user) => protector.CreateProtector(user.Id.ToString());

    // Recovery codes

    public async Task ReplaceCodesAsync(Account user, IEnumerable<string> recoveryCodes, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // Saved with the new ones, or not at all.
        db.RecoveryCodes.RemoveRange(await db.RecoveryCodes.Where(c => c.AccountId == user.Id).ToListAsync(ct));
        db.RecoveryCodes.AddRange(recoveryCodes.Select(c => new RecoveryCodeEntity { Id = Guid.CreateVersion7(), AccountId = user.Id, Hash = hasher.HashPassword(user, c), MadeAt = now }));
    }

    /// <summary>Whether it was one of theirs and not used. It is now: of two at once, one is let in.</summary>
    public async Task<bool> RedeemCodeAsync(Account user, string code, CancellationToken ct)
    {
        if (TypedCode.Read(code) is not { } read) return false;
        foreach (var kept in await db.RecoveryCodes.AsNoTracking().Where(c => c.AccountId == user.Id && c.UsedAt == null).ToListAsync(ct))
        {
            if (hasher.VerifyHashedPassword(user, kept.Hash, read) == PasswordVerificationResult.Failed) continue;
            var now = clock.GetUtcNow();
            return await db.RecoveryCodes.Where(c => c.Id == kept.Id && c.UsedAt == null).ExecuteUpdateAsync(c => c.SetProperty(x => x.UsedAt, now), ct) == 1;
        }

        return false;
    }

    public Task<int> CountCodesAsync(Account user, CancellationToken ct) => db.RecoveryCodes.CountAsync(c => c.AccountId == user.Id && c.UsedAt == null, ct);

    private static Task Done(Action change)
    {
        change();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        // The context is the scope's.
    }
}
