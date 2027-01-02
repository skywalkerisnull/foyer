using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Each browser signed in with one of Foyer's own accounts, and when it last showed who it was. It lasts as long as a sign-in does in Foyer itself (ADR-0020).</summary>
internal sealed class AccountSessions(AccountsDbContext db, KnownDevices devices, EndedSessions ended, Recovery recovery, ISettings settings, TimeProvider clock)
{
    public const string Scheme = "foyer.account", Cookie = "__Host-foyer.account";

    /// <summary>Let in by a recovery code: it's for making a new way in, and opens nothing else.</summary>
    public const string Recovered = "recovery";

    /// <summary>A whole session that took that one's place. It alone may say what's lost without showing again who it is (<see cref="AgainPages.Lost"/>). In no token.</summary>
    public const string CameBack = "came-back";

    /// <summary>When staying signed in is turned off.</summary>
    private static readonly TimeSpan Short = TimeSpan.FromHours(12);

    private (TimeSpan Idle, TimeSpan Most) Lasts => settings.Get(ServerSettings.SignedInIdle) is > 0 and var idle ? (TimeSpan.FromDays(idle), TimeSpan.FromDays(settings.Get(ServerSettings.SignedInMost))) : (Short, Short);

    /// <summary>They've shown who they are, with a whole method. Whatever this browser was signed in with until now ends.</summary>
    /// <param name="http">Theirs.</param>
    /// <param name="shown">Who they are, and how they showed it.</param>
    /// <param name="ct">Stops it.</param>
    /// <returns>False when what they showed isn't good any more: removed, changed or recovered while they were signing in. Then there's no session. The same while somebody else is getting back in with a code from
    /// paper, and <see cref="Held"/> says so.</returns>
    public async Task<bool> BeginAsync(HttpContext http, Shown shown, CancellationToken ct)
    {
        await recovery.PutBackAsync(shown.Account.Id, ct);
        // The browser the code was typed in, where they've found a passkey they had already.
        var typedHere = http.Request.Cookies.ContainsKey(Cookie) && await OfAsync(http, ct) is { } here && here.Account.Id == shown.Account.Id && here.Session.Methods.Any(m => m is Recovered or CameBack);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // It was looked at before, and may have been taken away since. With the account held, whoever takes it away is either done, and seen here, or waits and then ends this session with the others.
        if (await LockAsync(shown.Account.Id, ct) is not { } account || !await IsGoodAsync(shown, account, ct)) return false;
        if (account.RecoveredAt is { } recovered && shown.Recovery != recovered)
        {
            // Only in the browser it was typed in, until they've finished. A passkey made in it may be on the lost phone a moment later, when both are on one Apple or Google account.
            if (!typedHere)
            {
                http.Items[HeldItem] = recovery.Left(account) ?? TimeSpan.Zero;
                return false;
            }

            shown = shown.Finishing(recovered);
        }

        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        // Never before a recovery it comes after, whatever another container's clock says.
        if (account.RecoveredAt > now) now = account.RecoveredAt.Value;
        var session = new SessionEntity { Id = Guid.NewGuid(), AccountId = account.Id, Methods = shown.Methods, MadeAt = now, ProvedAt = now, UsedAt = now, EndsAt = now + (idle < most ? idle : most), Device = DeviceKind.Of(http.Request).Said(http.Request),
            KnownBy = shown.IsRecovery ? null : await devices.RememberAsync(http, account, ct) };
        await db.BulkInsertAsync([session], ct);
        // They're in, so nobody needs to let them in again. In a recovery that isn't so until it's finished (Recovery.FinishAsync).
        if (account.RecoveredAt is null) await db.OneTimeCodes.Where(c => c.Replaces == account.Subject).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        // Only now: refused, they keep what they had. In a recovery it's kept aside instead of ended, for when they don't finish.
        Guid? aside = null;
        if (account.RecoveredAt is null) await EndAsync(http, ct);
        else if (await InCookieAsync(http) is { } before)
        {
            aside = before.InRecovery ? before.Aside : before.Id;
            if (before.InRecovery) await EndAsync(before.Id, ct);
        }

        await KeepAsync(http, session.Id, account.RecoveredAt is not null, aside, new AuthenticationProperties { IsPersistent = true, IssuedUtc = now, ExpiresUtc = now + most });
        return true;
    }

    /// <summary>What this browser's cookie names.</summary>
    /// <param name="Id">The session.</param>
    /// <param name="InRecovery">It was made in a recovery that hadn't been finished.</param>
    /// <param name="Aside">The one the browser had before that recovery. It's the browser's again if nobody finishes.</param>
    private sealed record Kept(Guid Id, bool InRecovery, Guid? Aside, AuthenticationProperties Properties);

    private const string AsideClaim = "aside";

    private static async Task<Kept?> InCookieAsync(HttpContext http) => await http.AuthenticateAsync(Scheme) is { Principal: { } who, Properties: { } properties } && Id(who) is { } id
        ? new(id, who.HasClaim(c => c.Type == AsideClaim), Guid.TryParseExact(who.FindFirst(AsideClaim)?.Value, "N", out var aside) ? aside : null, properties) : null;

    private static Task KeepAsync(HttpContext http, Guid id, bool inRecovery, Guid? aside, AuthenticationProperties properties)
    {
        var who = new ClaimsIdentity([new Claim("sid", id.ToString("N"))], Scheme);
        if (inRecovery) who.AddClaim(new(AsideClaim, aside?.ToString("N") ?? ""));
        return http.SignInAsync(Scheme, new ClaimsPrincipal(who), properties);
    }

    /// <summary>The recovery made in this browser is finished, and that's saved: what it had before is over.</summary>
    public async Task FinishedAsync(HttpContext http, CancellationToken ct)
    {
        if (await InCookieAsync(http) is not { InRecovery: true } here) return;
        if (here.Aside is { } before) await EndAsync(before, ct);
        await KeepAsync(http, here.Id, false, null, here.Properties);
    }

    /// <summary>How long a recovery still keeps this browser out, when it was signed in and may be again afterwards. Null when it isn't that.</summary>
    public async Task<TimeSpan?> KeptOutAsync(HttpContext http, CancellationToken ct)
    {
        if (await InCookieAsync(http) is not { } here) return null;
        var now = clock.GetUtcNow();
        Guid[] either = here.Aside is { } before ? [here.Id, before] : [here.Id];
        var accounts = await db.Sessions.AsNoTracking().Where(s => either.Contains(s.Id) && s.EndedAt == null && s.EndsAt > now)
            .Join(db.Accounts.AsNoTracking(), s => s.AccountId, a => a.Id, (s, a) => new { s.MadeAt, Account = a }).Where(f => f.Account.RecoveredAt > f.MadeAt).Select(f => f.Account).ToListAsync(ct);
        return accounts.Select(recovery.Left).FirstOrDefault(l => l is not null);
    }

    private const string HeldItem = "foyer.account.held";

    /// <summary>How long a recovery still keeps them out, when that's why they weren't let in.</summary>
    public static TimeSpan? Held(HttpContext http) => http.Items[HeldItem] as TimeSpan?;

    private async Task<bool> IsGoodAsync(Shown shown, Account account, CancellationToken ct) =>
        (shown.Recovery is not { } recovery || account.RecoveredAt == recovery)
        && (shown.IsRecovery || (shown.Passkey is { } key ? await db.Passkeys.AnyAsync(p => p.Id == key && p.AccountId == account.Id, ct) : shown.Password is { } password && password == account.PasswordHash));

    /// <summary>The account as it is now, held until the caller's transaction ends. Signing in and every change to a way in do this first, so each sees what the other did. Null when it's gone.</summary>
    public async Task<Account?> LockAsync(Guid account, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Held only as long as a transaction.");
        return await db.Accounts.AsNoTracking().Where(a => a.Id == account).ForUpdate().FirstOrDefaultAsync(ct);
    }

    /// <summary>The same, for what somebody signed in is about to save: null too when their session has ended since the request began.</summary>
    public async Task<Account?> HoldAsync(SessionEntity session, CancellationToken ct) =>
        await LockAsync(session.AccountId, ct) is { } account && await Standing(session.Id, clock.GetUtcNow()).AnyAsync(ct) ? account : null;

    /// <summary>They've shown again who they are, in a session that goes on. False when it has ended meanwhile.</summary>
    public async Task<bool> ShownAgainAsync(SessionEntity session, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await HoldAsync(session, ct) is null) return false;
        var now = clock.GetUtcNow();
        await db.Sessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ProvedAt, now), ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>Whose this browser's is, and that it still stands.</summary>
    public async Task<(SessionEntity Session, Account Account)?> OfAsync(HttpContext http, CancellationToken ct)
    {
        if (await InCookieAsync(http) is not { } here) return null;
        if (await StandsAsync(here.Id, ct) is { } found) return found;
        // They began to get back in with a code from paper and never finished: it's as it was before that, in this browser too.
        if (here.Aside is not { } before || await StandsAsync(before, ct) is not { } again) return null;
        await KeepAsync(http, before, false, null, here.Properties);
        return again;
    }

    /// <summary>The session by what a token calls it, used now. Null when it has ended, or its account is gone.</summary>
    public async Task<(SessionEntity Session, Account Account)?> StandsAsync(Guid id, CancellationToken ct)
    {
        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        // Ended between the two, nothing is changed.
        var found = await Standing(id, now).FirstOrDefaultAsync(ct);
        if (found is null) return null;
        // From before a recovery that nobody finished in time: it's all as it was, and written down so by the first who comes by.
        if (found.Account.RecoveredAt is not null && found.Session.MadeAt < found.Account.RecoveryBegan)
        {
            await recovery.PutBackAsync(found.Account.Id, ct);
            return await StandsAsync(id, ct);
        }

        var (until, last) = (now + idle, found.Session.MadeAt + most);
        var ends = until < last ? until : last;
        if (await db.Sessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now).SetProperty(x => x.EndsAt, ends), ct) != 1) return null;
        (found.Session.UsedAt, found.Session.EndsAt) = (now, ends);
        return (found.Session, found.Account);
    }

    private sealed record Found(SessionEntity Session, Account Account);

    private IQueryable<Found> Standing(Guid id, DateTimeOffset now)
    {
        // What's set now may be less than when it began.
        var ((idle, most), began) = (Lasts, now - Recovery.Lasts);
        return db.Sessions.AsNoTracking().Where(s => s.Id == id && s.EndedAt == null && s.EndsAt > now && s.UsedAt > now - idle && s.MadeAt > now - most)
            .Join(db.Accounts.AsNoTracking(), s => s.AccountId, a => a.Id, (s, a) => new { Session = s, Account = a })
            // Somebody came back with a code from their paper, and hasn't said yet whether the others are still theirs.
            // Nor in half an hour: then that's over, and it's the others that stand.
            .Where(f => f.Account.RecoveredAt == null || (f.Account.RecoveryBegan > began ? f.Session.MadeAt >= f.Account.RecoveredAt : f.Session.MadeAt < f.Account.RecoveryBegan)).Select(f => new Found(f.Session, f.Account));
    }

    /// <summary>This browser is signed out. A token from it is renewed no more.</summary>
    public async Task EndAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.Cookies.ContainsKey(Cookie)) return;
        if (await InCookieAsync(http) is { } here)
        {
            await EndAsync(here.Id, ct);
            if (here.Aside is { } before) await EndAsync(before, ct);
        }

        await http.SignOutAsync(Scheme);
    }

    public async Task EndAsync(Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (await db.Sessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct) == 1) await ended.SayAsync([id]);
    }

    /// <summary>One of an account's, from elsewhere, and its browser with it: to sign in there again it's as new.</summary>
    public async Task EndOneAsync(SessionEntity here, Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await HoldAsync(here, ct) is not { } account || await db.Sessions.Where(s => s.Id == id && s.AccountId == account.Id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct) != 1) return;
            await db.Devices.Where(d => d.AccountId == account.Id && db.Sessions.Any(s => s.Id == id && s.KnownBy == d.Hash)).ExecuteDeleteAsync(ct);
            // Whoever it was may have made one to come back by. Which session made a code isn't written down, so all of them go.
            await DropCodesOfAsync(account.Id, ct);
            await transaction.CommitAsync(ct);
        }

        await ended.SayAsync([id]);
    }

    /// <summary>Those that stand, the newest used first.</summary>
    public Task<List<SessionEntity>> AllAsync(Account account, CancellationToken ct)
    {
        // Nobody sees the page before they've said what's lost after a recovery, so none waits for that here.
        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        return db.Sessions.AsNoTracking().Where(s => s.AccountId == account.Id && s.EndedAt == null && s.EndsAt > now && s.UsedAt > now - idle && s.MadeAt > now - most).OrderByDescending(s => s.UsedAt).ThenBy(s => s.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Tells every container which of an account's sessions don't stand, now that it's saved: to be called after <see cref="OthersOutAsync"/> or <see cref="StopAllAsync"/> and the transaction. Not within it: it's
    /// another connection. It's said even when whoever asked has gone. Cut short all the same, they're out at the next renewal.
    /// </summary>
    public async Task SayAsync(Account account)
    {
        var since = clock.GetUtcNow().AddHours(-1);
        await ended.SayAsync(await db.Sessions.Where(s => s.AccountId == account.Id && (s.EndedAt > since || (s.EndedAt == null && db.Accounts.Any(a => a.Id == s.AccountId && a.RecoveredAt > s.MadeAt)))).Select(s => s.Id).ToListAsync(CancellationToken.None));
    }

    /// <summary>After a recovery they've said the others are still theirs.</summary>
    public async Task StandAgainAsync(Account account, CancellationToken ct) =>
        await ended.TakeBackAsync(await db.Sessions.Where(s => s.AccountId == account.Id && s.EndedAt == null).Select(s => s.Id).ToListAsync(ct), ct);

    /// <summary>
    /// A way in is gone, or its secret is another: whoever else had it is out. All of the account's sessions and devices but this one, and every code it made for anybody, as a thief may have made one to come
    /// back by. In the transaction that holds the account.
    /// </summary>
    public async Task OthersOutAsync(HttpContext http, Account account, Guid here, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Sessions.Where(s => s.AccountId == account.Id && s.Id != here && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct);
        await devices.ForgetOthersAsync(http, account, ct);
        await DropCodesOfAsync(account.Id, ct);
    }

    /// <summary>The codes an account made for others to use, and its word for whoever has used one and doesn't have their place yet: without it they get none (<see cref="LetBackIn.SettleAsync"/>).</summary>
    public async Task DropCodesOfAsync(Guid account, CancellationToken ct)
    {
        await db.OneTimeCodes.Where(c => c.MadeBy == account).ExecuteDeleteAsync(ct);
        await db.Accounts.Where(a => a.LetInBy == account && a.PlaceToTake != null).ExecuteUpdateAsync(a => a.SetProperty(x => x.LetInBy, (Guid?)null), ct);
    }

    /// <summary>Those that are over, a month on.</summary>
    public Task TidyAsync(CancellationToken ct)
    {
        var before = clock.GetUtcNow().AddDays(-30);
        return db.Sessions.Where(s => s.EndsAt < before || s.EndedAt < before).ExecuteDeleteAsync(ct);
    }

    public static Guid? Id(ClaimsPrincipal? who) => Guid.TryParseExact(who?.FindFirst("sid")?.Value, "N", out var id) ? id : null;
}

/// <summary>Who somebody showed themselves to be, and by what: looked at again as their session is written (<see cref="AccountSessions.BeginAsync"/>).</summary>
/// <param name="Account">Who.</param>
/// <param name="Methods">How, in the words of RFC 8176: "hwk", "user", "pwd", "otp". <see cref="AccountSessions.Recovered"/> and <see cref="AccountSessions.CameBack"/> are ours.</param>
/// <param name="Passkey">The passkey's id, if it was one.</param>
/// <param name="Password">The password's hash, if it was that and an app's numbers.</param>
/// <param name="Recovery">The recovery it comes from or finishes. Good only while there hasn't been another.</param>
internal sealed record Shown(Account Account, string[] Methods, byte[]? Passkey = null, string? Password = null, DateTimeOffset? Recovery = null)
{
    public static Shown ByPasskey(Account account, byte[] id) => new(account, ["hwk", "user"], Passkey: id);
    public static Shown ByPassword(Account account) => new(account, ["pwd", "otp"], Password: account.PasswordHash);
    public static Shown ByRecovery(Account account, DateTimeOffset at) => new(account, [AccountSessions.Recovered], Recovery: at);

    /// <summary>By a code from paper alone: it's for making a new way in.</summary>
    public bool IsRecovery => Methods.Contains(AccountSessions.Recovered);

    /// <summary>With the new way in they made after their code.</summary>
    public Shown Finishing(DateTimeOffset? recovery) => recovery is null ? this : this with { Methods = [.. Methods, AccountSessions.CameBack], Recovery = recovery };
}
