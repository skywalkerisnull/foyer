using Foyer.Host.Auth;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// Getting back in with a code from paper, from the code to "Is anything lost?" (docs/design/accounts.md, "A code from paper, and who else has what"). While it lasts only the browser the code was typed in opens the
/// account, as somebody else may have the phone. Not finished in <see cref="Lasts"/>, it never was: everything is as before it, as somebody else may have the paper.
/// Nothing runs by the clock: what's over is put back by whoever comes next.
/// </summary>
internal sealed class Recovery(AccountsDbContext db, NewPasswords passwords, EndedSessions ended, TimeProvider clock)
{
    /// <summary>From the first code. Typing another makes it no longer.</summary>
    public static readonly TimeSpan Lasts = TimeSpan.FromMinutes(30);

    /// <summary>After one that nobody finished, before a code works again. In it whoever has the other ways in signs in, sees what happened, and gets new codes.</summary>
    public static readonly TimeSpan Between = TimeSpan.FromMinutes(30);

    /// <summary>How long the one that's under way still has. Null when there's none.</summary>
    public TimeSpan? Left(Account account) => account.RecoveryBegan is { } began && began + Lasts - clock.GetUtcNow() is var left && left > TimeSpan.Zero ? left : null;

    /// <summary>How long until a code works again.</summary>
    public TimeSpan? Rests(Account account) => account.RecoveryLeft is { } over && over + Between - clock.GetUtcNow() is var left && left > TimeSpan.Zero ? left : null;

    /// <summary>
    /// A code was right. None of the account's sessions stands from now on, nor any later one but theirs, and the password is put aside. In the transaction that holds the account.
    /// </summary>
    /// <returns>When, to go with their own session.</returns>
    public async Task<DateTimeOffset> BeginAsync(Account account, CancellationToken ct)
    {
        // As exact as the database keeps it, and after the newest session there is, whatever container's clock that one went by.
        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        if (await db.Sessions.Where(s => s.AccountId == account.Id).MaxAsync(s => (DateTimeOffset?)s.MadeAt, ct) is { } newest && newest >= now) now = newest.AddMicroseconds(1);
        // Another code, in the same half hour: what the first one made isn't to be found here afterwards.
        if (account.RecoveryBegan is { } began) await UndoAsync(account.Id, began, ct);
        if (await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == account.Id, ct) is { PasswordHash: { } hash, PasswordSays: var says } && await db.AuthenticatorKeys.AsNoTracking().FirstOrDefaultAsync(k => k.AccountId == account.Id, ct) is { } app)
            await db.BulkInsertAsync([new PasswordAsideEntity { AccountId = account.Id, Hash = hash, Says = says, Secret = app.Secret, MadeAt = app.MadeAt }], ct);
        await passwords.DropAsync(account.Id, ct);
        var first = account.RecoveryBegan ?? now;
        await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.NeedsCodes, true).SetProperty(x => x.RecoveredAt, now).SetProperty(x => x.RecoveryBegan, first).SetProperty(x => x.RecoveryLeft, (DateTimeOffset?)null), ct);
        return now;
    }

    /// <summary>A passkey made in one is known by when it was made, whatever this container's clock says.</summary>
    public Task MarkAsync(Guid account, byte[] passkey, CancellationToken ct) => db.Passkeys.Where(p => p.Id == passkey && db.Accounts.Any(a => a.Id == account && a.RecoveredAt > p.MadeAt))
        .ExecuteUpdateAsync(p => p.SetProperty(x => x.MadeAt, x => db.Accounts.Where(a => a.Id == account).Select(a => a.RecoveredAt!.Value).First()), ct);

    /// <summary>They've said what's lost: the old paper and the old password are gone. In the transaction that holds the account.</summary>
    public async Task FinishAsync(Account account, CancellationToken ct)
    {
        await db.RecoveryCodes.Where(c => c.AccountId == account.Id && c.MadeAt < account.RecoveryBegan).ExecuteDeleteAsync(ct);
        await db.PasswordsAside.Where(p => p.AccountId == account.Id).ExecuteDeleteAsync(ct);
        // They're in, so nobody needs to let them in again.
        await db.OneTimeCodes.Where(c => c.Replaces == account.Subject).ExecuteDeleteAsync(ct);
        await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.RecoveredAt, (DateTimeOffset?)null).SetProperty(x => x.RecoveryBegan, (DateTimeOffset?)null), ct);
    }

    /// <summary>Puts everything back when one is over that nobody finished. Before anybody signs in, and when a session from before it comes by.</summary>
    /// <returns>Whether there was one.</returns>
    public async Task<bool> PutBackAsync(Guid id, CancellationToken ct)
    {
        var over = clock.GetUtcNow() - Lasts;
        if (!await db.Accounts.AnyAsync(a => a.Id == id && a.RecoveryBegan <= over, ct)) return false;
        List<Guid> theirs, before;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await db.Accounts.AsNoTracking().Where(a => a.Id == id).ForUpdate().FirstOrDefaultAsync(ct) is not { RecoveryBegan: { } began } || began > over) return false;
            var now = clock.GetUtcNow();
            var standing = await db.Sessions.Where(s => s.AccountId == id && s.EndedAt == null).Select(s => new { s.Id, s.MadeAt }).ToListAsync(ct);
            (theirs, before) = ([.. standing.Where(s => s.MadeAt >= began).Select(s => s.Id)], [.. standing.Where(s => s.MadeAt < began).Select(s => s.Id)]);
            await db.Sessions.Where(s => s.AccountId == id && s.EndedAt == null && s.MadeAt >= began).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct);
            await UndoAsync(id, began, ct);
            await db.Accounts.Where(a => a.Id == id).ExecuteUpdateAsync(a => a.SetProperty(x => x.NeedsCodes, false).SetProperty(x => x.RecoveredAt, (DateTimeOffset?)null).SetProperty(x => x.RecoveryBegan, (DateTimeOffset?)null)
                .SetProperty(x => x.RecoveryLeft, began + Lasts), ct);
            await transaction.CommitAsync(ct);
        }

        // It's saved, so it's said whether or not they're still there.
        await ended.SayAsync(theirs);
        await ended.TakeBackAsync(before, CancellationToken.None);
        return true;
    }

    private async Task UndoAsync(Guid id, DateTimeOffset began, CancellationToken ct)
    {
        await db.Passkeys.Where(p => p.AccountId == id && p.MadeAt >= began).ExecuteDeleteAsync(ct);
        await db.RecoveryCodes.Where(c => c.AccountId == id && c.MadeAt >= began).ExecuteDeleteAsync(ct);
        await db.Devices.Where(d => d.AccountId == id && d.UsedAt >= began).ExecuteDeleteAsync(ct);
        await passwords.DropAsync(id, ct);
        if (await db.PasswordsAside.AsNoTracking().FirstOrDefaultAsync(p => p.AccountId == id, ct) is not { } aside) return;
        await db.Accounts.Where(a => a.Id == id).ExecuteUpdateAsync(a => a.SetProperty(x => x.PasswordHash, aside.Hash).SetProperty(x => x.PasswordSays, aside.Says), ct);
        await db.BulkInsertAsync([new AuthenticatorKeyEntity { AccountId = id, Secret = aside.Secret, MadeAt = aside.MadeAt }], ct);
        await db.PasswordsAside.Where(p => p.AccountId == id).ExecuteDeleteAsync(ct);
    }
}
