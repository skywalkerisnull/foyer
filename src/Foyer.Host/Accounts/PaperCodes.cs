using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// The ten codes somebody keeps on paper (docs/design/accounts.md, "The pages"). Until one has been typed back they're only in that browser, closed, and the ones before still work: nobody is left with
/// codes they never wrote down.
/// </summary>
internal sealed class PaperCodes(AccountsDbContext db, AccountManager accounts, IPasswordHasher<Account> hasher, SlowHashes slow, ClosedCookies cookies, AccountSessions sessions, Spent spent, TimeProvider clock)
{
    internal const string Cookie = "codes";

    /// <summary>To find a pen, or a printer.</summary>
    private static readonly TimeSpan Lasts = TimeSpan.FromHours(1);

    /// <param name="Id">Saved once: kept any longer, the same cookie would bring back codes that have been used.</param>
    /// <param name="Session">Whose they are.</param>
    /// <param name="Codes">The ten.</param>
    /// <param name="Asked">Which is to be typed back, from 1.</param>
    internal sealed record Shown(Guid Id, Guid Session, string[] Codes, int Asked);

    public Shown? Of(HttpContext http, SessionEntity session) => cookies.Of<Shown>(http, Cookie) is { } shown && shown.Session == session.Id ? shown : null;

    /// <summary>Ten new ones, for them to write down. Their username goes on the same paper, so they have one from now on.</summary>
    public async Task<(Shown Shown, string Username)> MakeAsync(HttpContext http, SessionEntity session, Account account, CancellationToken ct)
    {
        var username = account.Username ?? await NameAsync(account.Id, ct);
        var shown = new Shown(Guid.NewGuid(), session.Id, [.. Enumerable.Range(0, AccountManager.RecoveryCodes).Select(_ => TypedCode.New())], RandomNumberGenerator.GetInt32(AccountManager.RecoveryCodes) + 1);
        cookies.Keep(http, Cookie, shown, Lasts);
        return (shown, username);
    }

    internal async Task<string> NameAsync(Guid id, CancellationToken ct)
    {
        for (var n = 0; n < 5; n++)
        {
            var account = await accounts.FindByIdAsync(id.ToString()) ?? throw new InvalidOperationException("Their account is gone.");
            if (account.Username is { } has) return has;
            var free = await Usernames.FreeAsync(db, account.Name, ct);
            // Somebody else may just have got it.
            if ((await accounts.SetUserNameAsync(account, free)).Succeeded) return free;
        }

        throw new InvalidOperationException("No username was free.");
    }

    /// <summary>They typed the one that was asked for, so these are their codes from now on, and those before are over. False when it's another.</summary>
    public async Task<bool> KeepAsync(HttpContext http, Shown shown, SessionEntity session, Account account, string? typed, CancellationToken ct)
    {
        if (TypedCode.Read(typed) != shown.Codes[shown.Asked - 1]) return false;
        ClosedCookies.Forget(http, Cookie);
        // Done already, by a second press.
        if (!await spent.OnceAsync("paper-codes", shown.Id.ToString("N"), Lasts, ct)) return true;
        var (hashes, now) = (await slow.DoAsync(() => shown.Codes.Select(c => hasher.HashPassword(account, c)).ToList(), ct), clock.GetUtcNow());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await sessions.HoldAsync(session, ct) is not { } held) return false;
        // In a recovery the old paper is only over once they've finished: what goes now is what this one made before.
        var began = held.RecoveryBegan;
        if (held.RecoveredAt > now) now = held.RecoveredAt.Value;
        await db.RecoveryCodes.Where(c => c.AccountId == account.Id && (began == null || c.MadeAt >= began)).ExecuteDeleteAsync(ct);
        await db.BulkInsertAsync(hashes.Select(h => new RecoveryCodeEntity { Id = Guid.CreateVersion7(), AccountId = account.Id, Hash = h, MadeAt = now }).ToList(), ct);
        await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.NeedsCodes, false).SetProperty(x => x.RecoveryLeft, (DateTimeOffset?)null).SetProperty(x => x.Version, x => x.Version + 1), ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
