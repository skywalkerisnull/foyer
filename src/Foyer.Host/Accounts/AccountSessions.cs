using System.Security.Claims;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Each browser signed in with one of Foyer's own accounts, and when it last showed who it was. It lasts as long as a sign-in does in Foyer itself (ADR-0020).</summary>
internal sealed class AccountSessions(AccountsDbContext db, ISettings settings, TimeProvider clock)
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
    public async Task BeginAsync(HttpContext http, Account account, string[] methods, CancellationToken ct)
    {
        await EndAsync(http, ct);
        var (now, (idle, most)) = (clock.GetUtcNow(), Lasts);
        var session = new SessionEntity { Id = Guid.NewGuid(), AccountId = account.Id, Methods = methods, MadeAt = now, ProvedAt = now, UsedAt = now, EndsAt = now + (idle < most ? idle : most) };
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

    public Task EndAsync(Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Sessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct);
    }

    /// <summary>All of an account's but this one.</summary>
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
