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
    AccountSessions sessions, Recovery recovery, IConfiguration configuration, TimeProvider clock, ILogger<LetBackIn> log)
{
    /// <summary>Whether it's offered at all: nowhere, until step 8 of docs/design/accounts.md is there to tell everybody of it. In code and no setting, as no home may turn it on before.</summary>
    internal sealed record Offer(bool Yes);

    public const string Purpose = "let-in";
    public static readonly TimeSpan Lasts = TimeSpan.FromDays(7);

    internal const string Cookie = "let-in";
    private static readonly TimeSpan CookieLasts = TimeSpan.FromMinutes(30);

    /// <summary>Who they'll be. The ids are made once, so that done again after a failure it's the same account.</summary>
    internal sealed record Begun(string Code, Guid Id, string Subject, string Name);

    /// <summary>Whether this account may let that person back in, now: a confirmed adult here, for somebody else who signs in.</summary>
    /// <returns>Both of them, and who's asking as the home knows them; or why not.</returns>
    public async Task<((PersonEntity Me, ClaimsPrincipal As, PersonEntity Who)? Yes, string Why)> MayAsync(Account account, Guid person, CancellationToken ct, bool toCancel = false)
    {
        if (recovery.Left(account) is not null) return (null, "Somebody is getting back in to your account with a code from paper. Finish that first.");
        var issuer = AccountsSetup.PublicAddress(configuration).AbsoluteUri;
        var me = await place.InHomeAsync(new(new ClaimsIdentity([new("sub", account.Subject), new("name", account.Name), new("iss", issuer)], "foyer", "name", null)), ct);
        var mine = await home.People.AsNoTracking().FirstOrDefaultAsync(p => p.Subject == account.Subject, ct);
        if (mine is null || !me.IsAdult()) return (null, "Only an adult of this home can let somebody back in.");
        if (!await signIns.MaySayAsync(person, mine, me, ct)) return (null, "Another adult has to say that it's you first.");
        var who = await home.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == person, ct);
        return who is null ? (null, "They aren't here any more.")
            : who.Id == mine.Id ? (null, "That's you. Another adult has to do it for you.")
            : who.Subject is null ? (null, $"{who.Name} has never signed in, so there's no account to replace.")
            : !toCancel && await signIns.WhyNotBackInAsync(who, mine, ct) is { } why ? (null, why)
            : ((mine, me, who), "");
    }

    /// <summary>A code for them. Any before it for the same person is over. Null when whoever makes it has been signed out meanwhile.</summary>
    public async Task<string?> InviteAsync(SessionEntity by, PersonEntity whom, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await sessions.HoldAsync(by, ct) is null) return null;
        var code = await codes.MakeAsync(Purpose, Lasts, ct, by.AccountId, whom.Id, whom.Subject);
        await transaction.CommitAsync(ct);
        return code;
    }

    /// <summary>Whether one waits for them that's still good.</summary>
    public async Task<bool> WaitingAsync(Guid person, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var subject = await home.People.AsNoTracking().Where(p => p.Id == person).Select(p => p.Subject).FirstOrDefaultAsync(ct);
        return subject is not null && await db.OneTimeCodes.AnyAsync(c => c.Purpose == Purpose && c.About == person && c.Replaces == subject && c.UsedAt == null && c.EndsAt > now, ct);
    }

    public Task CancelAsync(Guid person, CancellationToken ct) => db.OneTimeCodes.Where(c => c.Purpose == Purpose && c.About == person).ExecuteDeleteAsync(ct);

    /// <summary>They typed it. False when it isn't good.</summary>
    public async Task<bool> BeginAsync(HttpContext http, string? typed, CancellationToken ct)
    {
        if (await FindAsync(typed, ct) is not { } found) return false;
        cookies.Keep(http, Cookie, new Begun(typed!, Guid.NewGuid(), Guid.NewGuid().ToString("N"), found.Who.Name), CookieLasts);
        return true;
    }

    public Begun? Of(HttpContext http) => cookies.Of<Begun>(http, Cookie);

    /// <summary>Whom it's for, while whoever made it could still make it, and while they still sign in with what it replaces.</summary>
    private async Task<(PersonEntity Me, ClaimsPrincipal As, PersonEntity Who)?> FindAsync(string? typed, CancellationToken ct) =>
        await codes.FindAsync(Purpose, typed, ct) is { MadeBy: { } by, About: { } person, Replaces: { } from } && await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == by, ct) is { } maker
            && (await MayAsync(maker, person, ct)).Yes is { } may && may.Who.Subject == from ? may : null;

    public Task<string> AskAsync(HttpContext http, Begun begun) => passkeys.AskToMakeAsync(http, New(begun));
    public Task<string> UsernameAsync(Begun begun, CancellationToken ct) => Usernames.FreeAsync(db, begun.Name, ct);

    public async Task<Shown?> MakeAsync(HttpContext http, Begun begun, string answer, string device, CancellationToken ct)
    {
        byte[]? id = null;
        return await MakeAsync(http, begun, null, async a => (id = await passkeys.AddAsync(http, a, answer, device, ct)) is not null, ct) is { } account ? Shown.ByPasskey(account, id!) : null;
    }

    public async Task<Shown?> MakeAsync(HttpContext http, Begun begun, NewPasswords.Chosen chosen, string? numbers, CancellationToken ct) =>
        await MakeAsync(http, begun, chosen.Username, a => passwords.SaveAsync(a, chosen, numbers, ct), ct) is { } account ? Shown.ByPassword(account) : null;

    /// <summary>
    /// The account and its way in, and then their place. The accounts and the home are kept apart, with a connection each and perhaps a database user each, so it can't be one transaction. Instead the account says
    /// what it has still to do: cut short anywhere, it's done by their next page or by the next start (<see cref="SettleAsync"/>), and until then the home is as it was.
    /// Null when the code is over, the way in isn't good, or the place can't be theirs.
    /// </summary>
    private async Task<Account?> MakeAsync(HttpContext http, Begun begun, string? username, Func<Account, Task<bool>> wayIn, CancellationToken ct)
    {
        // Before the transaction: it asks the home and who runs Foyer, and that last needs the accounts' only connection. What may have changed by then is the code, which is gone with whatever ends it, and the
        // place, which is looked at again as it's taken.
        if (await FindAsync(begun.Code, ct) is not { } found || await codes.FindAsync(Purpose, begun.Code, ct) is not { } code) return null;
        Account account;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await codes.TakeAsync(Purpose, begun.Code, ct)) return null;
            account = New(begun);
            (account.Username, account.NeedsCodes) = (username ?? await UsernameAsync(begun, ct), true);
            (account.PlaceToTake, account.PlaceTakenFrom, account.LetInBy) = (found.Who.Id, found.Who.Subject, code.MadeBy);
            if (!(await accounts.CreateAsync(account)).Succeeded || !await wayIn(account)) return null;
            await transaction.CommitAsync(ct);
        }

        ClosedCookies.Forget(http, Cookie);
        try
        {
            // To the end, though the browser may have gone.
            if (await SettleAsync(account, CancellationToken.None)) return account;
            // Refused by what has changed since it was looked at. Nobody got in by it, so the code isn't used up.
            await codes.GiveBackAsync(Purpose, begun.Code, CancellationToken.None);
            return null;
        }
        catch (NotYetException)
        {
            return account;
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Somebody was let back in and doesn't have their place yet. It's tried again at their next page, and when Foyer starts.");
            return account;
        }
    }

    /// <summary>Gives an account the place it was made for, if it still has to. Done twice, or by two at once, it's the same.</summary>
    /// <returns>False when the place can't be theirs any more, as whoever let them in isn't an adult here now: then the account, which has never been anywhere, is gone.</returns>
    public async Task<bool> SettleAsync(Account account, CancellationToken ct)
    {
        if (account is not { PlaceToTake: { } person, PlaceTakenFrom: { } from }) return true;
        // Whoever let them in is being recovered, which may end their word or leave it as it was. Until that's known it's neither given nor refused.
        if (await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => db.Accounts.Any(w => w.Id == account.Id && w.LetInBy == a.Id), ct) is { } maker && recovery.Left(maker) is { } left)
            throw new NotYetException(left);
        var theirs = await TakePlaceAsync(account, person, from, ct);
        // Whoever has it is looked at last: another container may have given it to them just before this one was refused.
        if (!theirs && await home.People.AsNoTracking().Where(p => p.Id == person).Select(p => p.Subject).FirstOrDefaultAsync(ct) != account.Subject)
        {
            await db.Accounts.Where(a => a.Id == account.Id && a.PlaceToTake != null).ExecuteDeleteAsync(ct);
            return false;
        }

        await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.PlaceToTake, (Guid?)null).SetProperty(x => x.PlaceTakenFrom, (string?)null).SetProperty(x => x.LetInBy, (Guid?)null), ct);
        return true;
    }

    /// <summary>Whoever let them in is getting back in to their own account, so their place has to wait.</summary>
    internal sealed class NotYetException(TimeSpan lasts) : Exception("Whoever let them in is getting back in to their own account.")
    {
        public TimeSpan Lasts => lasts;
    }

    private async Task<bool> TakePlaceAsync(Account account, Guid person, string from, CancellationToken ct)
    {
        // Theirs already: it was cut short after the home had it. Asked first, as whoever let them in may have left since.
        if (await home.People.AsNoTracking().AnyAsync(p => p.Id == person && p.Subject == account.Subject, ct)) return true;
        // As it is now: their word may have been taken back since this account was read.
        if (await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => db.Accounts.Any(w => w.Id == account.Id && w.LetInBy == a.Id), ct) is not { } maker || (await MayAsync(maker, person, ct)).Yes is not { } may) return false;
        try
        {
            return await signIns.LetBackInAsync(person, from, new SignIn(account.Subject, account.Name, false, AccountsSetup.PublicAddress(configuration).AbsoluteUri, null, account.Username), may.Me, may.As, ct);
        }
        catch (RpcException e)
        {
            log.LogInformation("Somebody couldn't be let back in: {Kind}.", e.StatusCode);
            return false;
        }
    }

    /// <summary>Those that were cut short, as Foyer starts.</summary>
    public async Task SettleAllAsync(CancellationToken ct)
    {
        foreach (var account in await db.Accounts.AsNoTracking().Where(a => a.PlaceToTake != null).ToListAsync(ct))
        {
            try
            {
                await SettleAsync(account, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Somebody who was let back in still doesn't have their place. It's tried again at their next page.");
            }
        }
    }

    private Account New(Begun begun) => new() { Id = begun.Id, Subject = begun.Subject, Name = begun.Name, MadeAt = clock.GetUtcNow() };
}
