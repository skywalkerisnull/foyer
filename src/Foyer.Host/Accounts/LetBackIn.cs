using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// An adult lets somebody back in who has lost every way in (docs/design/accounts.md, "Another adult"): a new account takes their place in the home. What was private to them, and what only some are let into,
/// doesn't come along, and the old account stays as it was. That it's really them, an adult then says as of anyone who's just been linked (ADR-0014).
/// </summary>
internal sealed class LetBackIn(AccountsDbContext db, HomeDbContext home, AccountManager accounts, OneTimeCodes codes, Passkeys passkeys, NewPasswords passwords, SignIns signIns, PlaceHere place, ClosedCookies cookies,
    IConfiguration configuration, TimeProvider clock, ILogger<LetBackIn> log)
{
    public const string Purpose = "let-in";
    public static readonly TimeSpan Lasts = TimeSpan.FromDays(7);

    internal const string Cookie = "let-in";
    private static readonly TimeSpan CookieLasts = TimeSpan.FromMinutes(30);

    /// <summary>Who they'll be. The ids are made once, so that done again after a failure it's the same account.</summary>
    internal sealed record Begun(string Code, Guid Id, string Subject, string Name);

    /// <summary>Whether this account may let that person back in, now: a confirmed adult here, for somebody else who signs in.</summary>
    /// <returns>Both of them, and who's asking as the home knows them; or why not.</returns>
    public async Task<((PersonEntity Me, ClaimsPrincipal As, PersonEntity Who)? Yes, string Why)> MayAsync(Account account, Guid person, CancellationToken ct)
    {
        var issuer = AccountsSetup.PublicAddress(configuration).AbsoluteUri;
        var me = await place.InHomeAsync(new(new ClaimsIdentity([new("sub", account.Subject), new("name", account.Name), new("iss", issuer)], "foyer", "name", null)), ct);
        var mine = await home.People.AsNoTracking().FirstOrDefaultAsync(p => p.Subject == account.Subject, ct);
        if (mine is null || !me.IsAdult()) return (null, "Only an adult of this home can let somebody back in.");
        if (!await signIns.MaySayAsync(person, mine, me, ct)) return (null, "Another adult has to say that it's you first.");
        var who = await home.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == person, ct);
        return who is null ? (null, "They aren't here any more.")
            : who.Id == mine.Id ? (null, "That's you. Another adult has to do it for you.")
            : who.Subject is null ? (null, $"{who.Name} has never signed in, so there's no account to replace.")
            : ((mine, me, who), "");
    }

    /// <summary>A code for them. Any before it for the same person is over.</summary>
    public Task<string> InviteAsync(Account by, Guid person, CancellationToken ct) => codes.MakeAsync(Purpose, Lasts, ct, by.Id, person);

    public Task CancelAsync(Guid person, CancellationToken ct) => db.OneTimeCodes.Where(c => c.Purpose == Purpose && c.About == person).ExecuteDeleteAsync(ct);

    /// <summary>They typed it. False when it isn't good.</summary>
    public async Task<bool> BeginAsync(HttpContext http, string? typed, CancellationToken ct)
    {
        if (await FindAsync(typed, ct) is not { } found) return false;
        cookies.Keep(http, Cookie, new Begun(typed!, Guid.NewGuid(), Guid.NewGuid().ToString("N"), found.Who.Name), CookieLasts);
        return true;
    }

    public Begun? Of(HttpContext http) => cookies.Of<Begun>(http, Cookie);

    /// <summary>Whom it's for, while whoever made it could still make it.</summary>
    private async Task<(PersonEntity Me, ClaimsPrincipal As, PersonEntity Who)?> FindAsync(string? typed, CancellationToken ct) =>
        await codes.FindAsync(Purpose, typed, ct) is { MadeBy: { } by, About: { } person } && await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == by, ct) is { } maker
            ? (await MayAsync(maker, person, ct)).Yes : null;

    public Task<string> AskAsync(HttpContext http, Begun begun) => passkeys.AskToMakeAsync(http, New(begun));
    public Task<string> UsernameAsync(Begun begun, CancellationToken ct) => Usernames.FreeAsync(db, begun.Name, ct);

    public Task<Account?> MakeAsync(HttpContext http, Begun begun, string answer, string device, CancellationToken ct) => MakeAsync(http, begun, null, a => passkeys.AddAsync(http, a, answer, device, ct), ct);
    public Task<Account?> MakeAsync(HttpContext http, Begun begun, NewPasswords.Chosen chosen, string? numbers, CancellationToken ct) => MakeAsync(http, begun, chosen.Username, a => passwords.SaveAsync(a, chosen, numbers, ct), ct);

    /// <summary>The account, its way in and their place: all of it or nothing. Null when the code is over or the way in isn't good.</summary>
    private async Task<Account?> MakeAsync(HttpContext http, Begun begun, string? username, Func<Account, Task<bool>> wayIn, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await FindAsync(begun.Code, ct) is not { } found || !await codes.TakeAsync(Purpose, begun.Code, ct)) return null;
        var account = New(begun);
        (account.Username, account.NeedsCodes) = (username ?? await UsernameAsync(begun, ct), true);
        if (!(await accounts.CreateAsync(account)).Succeeded || !await wayIn(account)) return null;
        try
        {
            // In the home's own tables, by another connection. Before the account is saved: done without it, the same is done again by the next try, and nobody can sign in meanwhile.
            await signIns.LetBackInAsync(found.Who.Id, new SignIn(account.Subject, account.Name, false, AccountsSetup.PublicAddress(configuration).AbsoluteUri, null, account.Username), found.Me, found.As, ct);
        }
        catch (RpcException e)
        {
            log.LogInformation("Somebody couldn't be let back in: {Kind}.", e.StatusCode);
            return null;
        }

        await transaction.CommitAsync(ct);
        ClosedCookies.Forget(http, Cookie);
        return account;
    }

    private Account New(Begun begun) => new() { Id = begun.Id, Subject = begun.Subject, Name = begun.Name, MadeAt = clock.GetUtcNow() };
}
