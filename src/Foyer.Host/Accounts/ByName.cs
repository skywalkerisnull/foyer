using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// The ways in that take a username: a password with an app's numbers, and a recovery code. A name nobody has gets the same words as a wrong password or code, after the same work: as many questions to the
/// database, and as many slow hashes, against one that's made up.
/// </summary>
internal sealed class ByName(AccountsDbContext db, AccountManager accounts, IPasswordHasher<Account> hasher, SlowHashes slow, Attempts attempts, StolenPasswords stolen, Recovery recovery, AccountSessions sessions,
    ClosedCookies cookies, Spent spent, TimeProvider clock)
{
    internal const string Cookie = "half";
    private static readonly TimeSpan HalfLasts = TimeSpan.FromMinutes(10);

    /// <summary>Their password was right, and the app's numbers are still to come.</summary>
    /// <param name="Id">Good for one sign-in.</param>
    /// <param name="Account">Whose.</param>
    /// <param name="Password">Which password it was, so that one changed meanwhile ends this.</param>
    /// <param name="Says">What's known of it by now.</param>
    internal sealed record Half(Guid Id, Guid Account, string Password, PasswordSays Says);

    /// <summary>Who it is, or how long to wait; neither when it was wrong and the next try may come at once.</summary>
    internal sealed record Found(Account? Who, Waiting? Wait = null);

    /// <summary>The same once it's all been shown.</summary>
    internal sealed record In(Shown? Who, Waiting? Wait = null);

    private static string Stamp(Account account) => Convert.ToHexString(Hashes.Of("password", account.PasswordHash ?? ""));

    private Task<Account?> FindAsync(string? username, CancellationToken ct)
    {
        var key = Attempts.Key(username);
        return db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.UsernameKey == key, ct);
    }

    /// <summary>The same, with what a recovery that nobody finished had changed put back.</summary>
    private async Task<Account?> FoundAsync(string? username, CancellationToken ct)
    {
        var account = await FindAsync(username, ct);
        return await recovery.PutBackAsync(account?.Id ?? Guid.Empty, ct) ? await FindAsync(username, ct) : account;
    }

    /// <summary>One slow hash, whoever's it is and whether there's one at all.</summary>
    private async Task<bool> IsPasswordAsync(Account? account, string? typed, CancellationToken ct)
    {
        // Longer than any can be. What's hashed then is anything.
        var (said, whose) = (typed is { Length: <= AccountRules.PasswordMax } ? typed : "", account?.PasswordHash);
        var right = await slow.DoAsync(() => hasher.VerifyHashedPassword(account!, whose ?? slow.MadeUp, said) != PasswordVerificationResult.Failed, ct);
        return right && whose is not null;
    }

    /// <summary>The first half. When it's right, this browser may go on to the numbers.</summary>
    public async Task<Found> PasswordAsync(HttpContext http, string? username, string? password, CancellationToken ct)
    {
        var (one, wait) = await attempts.BeginAsync(http, username, guessable: true, ct);
        if (one is null) return new(null, wait);
        var account = await FoundAsync(username, ct);
        var whose = account?.Id ?? Guid.Empty;
        // Asked for everyone alike. It's there only while somebody is getting back in, who may have a new one by now.
        var aside = await db.PasswordsAside.AsNoTracking().FirstOrDefaultAsync(p => p.AccountId == whose, ct);
        var isOld = aside is not null && account!.PasswordHash is null;
        if (isOld) account!.PasswordHash = aside!.Hash;
        if (!await IsPasswordAsync(account, password, ct)) return new(null, one.Wait);
        await attempts.TakeBackAsync(one, ct);
        if (isOld) return new(null, new(Waits.BeingRecovered, recovery.Left(account!) ?? TimeSpan.Zero, 0, false));
        // The list couldn't be reached when they chose it, so it's asked now. By its hash alone nobody can ask.
        var says = account!.PasswordSays == PasswordSays.NotLookedUp ? await stolen.OfAsync(password!, ct) : account.PasswordSays;
        cookies.Keep(http, Cookie, new Half(Guid.NewGuid(), account.Id, Stamp(account), says), HalfLasts);
        return new(account);
    }

    public Half? HalfOf(HttpContext http) => cookies.Of<Half>(http, Cookie);

    /// <summary>The second half. They're in when it's right.</summary>
    public async Task<In> NumbersAsync(HttpContext http, Half half, string? numbers, CancellationToken ct)
    {
        if (await accounts.FindByIdAsync(half.Account.ToString()) is not { PasswordHash: not null } account || Stamp(account) != half.Password) return new(null);
        var (one, wait) = await attempts.BeginAsync(http, account.Username, guessable: true, ct);
        if (one is null) return new(null, wait);
        if (!await accounts.IsAppsAsync(account, numbers) || !await spent.OnceAsync("half", half.Id.ToString("N"), HalfLasts, ct)) return new(null, one.Wait);
        await attempts.StartAgainAsync(one, ct);
        if (account.PasswordSays != half.Says)
        {
            await db.Accounts.Where(a => a.Id == account.Id && a.PasswordHash == account.PasswordHash).ExecuteUpdateAsync(a => a.SetProperty(x => x.PasswordSays, half.Says), ct);
            account.PasswordSays = half.Says;
        }

        ClosedCookies.Forget(http, Cookie);
        return new(Shown.ByPassword(account));
    }

    /// <summary>Whether it's still them, by both halves at once, for the one thing they're sent with.</summary>
    public async Task<bool> IsStillAsync(HttpContext http, Account account, string? password, string? numbers, CancellationToken ct)
    {
        var (one, _) = await attempts.BeginAsync(http, account.Username, guessable: true, ct);
        if (one is null || !await IsPasswordAsync(account, password, ct) || !await accounts.IsAppsAsync(account, numbers)) return false;
        await attempts.TakeBackAsync(one, ct);
        return true;
    }

    /// <summary>
    /// One of their codes from paper. It's used up, everywhere else is signed out, and the old password and its app are put aside, as whoever found the phone may know them. This browser may then make a new way in
    /// and nothing more (<see cref="AccountPages.Before"/>). Passkeys stay: they may still have the other phone.
    /// </summary>
    public async Task<Found> RecoverAsync(HttpContext http, string? username, string? code, CancellationToken ct)
    {
        var (one, wait) = await attempts.BeginAsync(http, username, guessable: false, ct);
        if (one is null) return new(null, wait);
        var account = await FoundAsync(username, ct);
        var (whose, read) = (account?.Id ?? Guid.Empty, TypedCode.Read(code) ?? "");
        // In a recovery those it made come first, once they've been written down: they're on the paper that's in hand.
        var newer = account?.RecoveryBegan is { } began && await db.RecoveryCodes.AnyAsync(c => c.AccountId == whose && c.MadeAt >= began, ct) ? began : DateTimeOffset.MinValue;
        var codes = await db.RecoveryCodes.AsNoTracking().Where(c => c.AccountId == whose && c.UsedAt == null && c.MadeAt >= newer).OrderBy(c => c.Id).Take(AccountManager.RecoveryCodes).ToListAsync(ct);
        // Ten each time, and all ten: how many are left, which it was and whether there's anybody all take the same.
        var which = await slow.DoAsync(() => Enumerable.Range(0, AccountManager.RecoveryCodes)
            .Where(n => hasher.VerifyHashedPassword(account!, n < codes.Count ? codes[n].Hash : slow.MadeUp, read) != PasswordVerificationResult.Failed && n < codes.Count).ToList(), ct);
        if (which is not [var found] || account is null) return new(null, one.Wait);
        // Somebody began with this paper a while ago and didn't finish. It isn't used up by being told to wait.
        if (recovery.Rests(account) is { } rests)
        {
            await attempts.TakeBackAsync(one, ct);
            return new(null, new(Waits.AfterRecovery, rests, 0, false));
        }

        var (id, now) = (codes[found].Id, clock.GetUtcNow());
        DateTimeOffset at;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await sessions.LockAsync(account.Id, ct) is not { } held || (held.RecoveryBegan is not null && recovery.Left(held) is null) || recovery.Rests(held) is not null || await db.RecoveryCodes.Where(c => c.Id == id && c.UsedAt == null).ExecuteUpdateAsync(c => c.SetProperty(x => x.UsedAt, now), ct) != 1) return new(null, one.Wait);
            // None made before now stands until they've said what's lost (AgainPages.Lost). Another recovery that isn't finished is one of them.
            await db.Devices.Where(d => d.AccountId == account.Id).ExecuteDeleteAsync(ct);
            await sessions.DropCodesOfAsync(account.Id, ct);
            at = await recovery.BeginAsync(held, ct);
            await transaction.CommitAsync(ct);
        }

        await sessions.SayAsync(account);
        await attempts.StartAgainAsync(one, ct);
        if (!await sessions.BeginAsync(http, Shown.ByRecovery(account, at), ct)) return new(null);
        // Whoever was signed in to Foyer in this browser, themselves from before perhaps.
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return new(account);
    }
}
