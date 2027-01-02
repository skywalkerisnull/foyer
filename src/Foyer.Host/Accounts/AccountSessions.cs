using System.Security.Claims;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Each browser signed in with one of Foyer's own accounts, and when it last showed who it was. It lasts as long as a sign-in does in Foyer itself (ADR-0020).</summary>
internal sealed class AccountSessions(AccountsDbContext db, EndedSessions ended, ISettings settings, TimeProvider clock)
{
    public const string Scheme = "foyer.account", Cookie = "__Host-foyer.account";

    /// <summary>Let in by a recovery code: it's for making a new way in, and opens nothing else.</summary>
    public const string Recovered = "recovery";

    /// <summary>When staying signed in is turned off.</summary>
    private static readonly TimeSpan Short = TimeSpan.FromHours(12);

    private (TimeSpan Idle, TimeSpan Most) Lasts => settings.Get(ServerSettings.SignedInIdle) is > 0 and var idle ? (TimeSpan.FromDays(idle), TimeSpan.FromDays(settings.Get(ServerSettings.SignedInMost))) : (Short, Short);

    /// <summary>They've shown who they are, with a whole method. Whatever this browser was signed in with until now ends.</summary>
    /// <param name="http">Theirs.</param>
    /// <param name="account">Who they are.</param>
    /// <param name="methods">How they showed it, in the words of RFC 8176: "hwk", "user", "pwd", "otp". <see cref="Recovered"/> is ours.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="knownBy">What their browser is known by from now on (<see cref="KnownDevices"/>).</param>
    public async Task BeginAsync(HttpContext http, Account account, string[] methods, CancellationToken ct, byte[]? knownBy = null)
    {
        await EndAsync(http, ct);
        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        var session = new SessionEntity { Id = Guid.NewGuid(), AccountId = account.Id, Methods = methods, MadeAt = now, ProvedAt = now, UsedAt = now, EndsAt = now + (idle < most ? idle : most), Device = DeviceKind.Of(http.Request).Said(http.Request), KnownBy = knownBy };
        await db.BulkInsertAsync([session], ct);
        await http.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sid", session.Id.ToString("N"))], Scheme)),
            new AuthenticationProperties { IsPersistent = true, IssuedUtc = now, ExpiresUtc = now + most });
    }

    /// <summary>Whose this browser's is, and that it still stands.</summary>
    public async Task<(SessionEntity Session, Account Account)?> OfAsync(HttpContext http, CancellationToken ct) =>
        Id((await http.AuthenticateAsync(Scheme)).Principal) is { } id ? await StandsAsync(id, ct) : null;

    /// <summary>The session by what a token calls it, used now. Null when it has ended, or its account is gone.</summary>
    public async Task<(SessionEntity Session, Account Account)?> StandsAsync(Guid id, CancellationToken ct)
    {
        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        // What's set now may be less than when it began. Ended between the two, nothing is changed.
        var found = await db.Sessions.AsNoTracking().Where(s => s.Id == id && s.EndedAt == null && s.EndsAt > now && s.UsedAt > now - idle && s.MadeAt > now - most)
            .Join(db.Accounts.AsNoTracking(), s => s.AccountId, a => a.Id, (s, a) => new { Session = s, Account = a })
            // Somebody came back with a code from their paper, and hasn't said yet whether the others are still theirs.
            .Where(f => f.Account.RecoveredAt == null || f.Session.MadeAt >= f.Account.RecoveredAt).FirstOrDefaultAsync(ct);
        if (found is null) return null;
        var (until, last) = (now + idle, found.Session.MadeAt + most);
        var ends = until < last ? until : last;
        if (await db.Sessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now).SetProperty(x => x.EndsAt, ends), ct) != 1) return null;
        (found.Session.UsedAt, found.Session.EndsAt) = (now, ends);
        return (found.Session, found.Account);
    }

    /// <summary>This browser is signed out. A token from it is renewed no more.</summary>
    public async Task EndAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.Cookies.ContainsKey(Cookie)) return;
        if (Id((await http.AuthenticateAsync(Scheme)).Principal) is { } id) await EndAsync(id, ct);
        await http.SignOutAsync(Scheme);
    }

    private async Task EndAsync(Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (await db.Sessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct) == 1) await ended.SayAsync([id]);
    }

    /// <summary>One of an account's, from elsewhere, and its browser with it: to sign in there again it's as new.</summary>
    /// <returns>False when it isn't theirs, or had ended.</returns>
    public async Task<bool> EndOneAsync(Account account, Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await db.Sessions.Where(s => s.Id == id && s.AccountId == account.Id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct) != 1) return false;
            await db.Devices.Where(d => d.AccountId == account.Id && db.Sessions.Any(s => s.Id == id && s.KnownBy == d.Hash)).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await ended.SayAsync([id]);
        return true;
    }

    /// <summary>Those that stand, the newest used first.</summary>
    public Task<List<SessionEntity>> AllAsync(Account account, CancellationToken ct)
    {
        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        return db.Sessions.AsNoTracking().Where(s => s.AccountId == account.Id && s.EndedAt == null && s.EndsAt > now && s.UsedAt > now - idle && s.MadeAt > now - most).OrderByDescending(s => s.UsedAt).ThenBy(s => s.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Tells every container which of an account's sessions don't stand, now that it's saved: to be called after <see cref="EndOthersAsync"/> and its transaction. Not within it: it's another connection, and this
    /// container has one for the accounts.
    /// </summary>
    public async Task SayAsync(Account account, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddHours(-1);
        await ended.SayAsync(await db.Sessions.Where(s => s.AccountId == account.Id && (s.EndedAt > since || (s.EndedAt == null && db.Accounts.Any(a => a.Id == s.AccountId && a.RecoveredAt > s.MadeAt)))).Select(s => s.Id).ToListAsync(ct));
    }

    /// <summary>After a recovery they've said the others are still theirs.</summary>
    public async Task StandAgainAsync(Account account, CancellationToken ct) =>
        await ended.TakeBackAsync(await db.Sessions.Where(s => s.AccountId == account.Id && s.EndedAt == null).Select(s => s.Id).ToListAsync(ct), ct);

    /// <summary>All of an account's but this one. <see cref="SayAsync"/> tells the others, once it's saved.</summary>
    public Task EndOthersAsync(Account account, Guid here, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Sessions.Where(s => s.AccountId == account.Id && s.Id != here && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct);
    }

    /// <summary>Those that are over, a month on.</summary>
    public Task TidyAsync(CancellationToken ct)
    {
        var before = clock.GetUtcNow().AddDays(-30);
        return db.Sessions.Where(s => s.EndsAt < before || s.EndedAt < before).ExecuteDeleteAsync(ct);
    }

    public static Guid? Id(ClaimsPrincipal? who) => Guid.TryParseExact(who?.FindFirst("sid")?.Value, "N", out var id) ? id : null;
}
