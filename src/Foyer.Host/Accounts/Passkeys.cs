using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// Making a passkey and signing in with one. Identity makes the questions and checks the answers; between the two, what was asked is kept in a cookie of its own for each of the two things. Identity's own
/// <c>SignInManager</c> keeps it where it also keeps whose password was right, so that a page that offers both would lose one of them (tried: each overwrote the other). And an answer is good once, where
/// Identity's could be given again by whoever has a copy of the cookie.
/// </summary>
internal sealed class Passkeys(IPasskeyHandler<Account> handler, AccountManager accounts, AccountsDbContext db, Spent spent, IDataProtectionProvider keys, TimeProvider clock, ILogger<Passkeys> log)
{
    /// <summary>For one account.</summary>
    public const int Most = 10;

    /// <summary>To find a phone and touch it. The browser is told five minutes.</summary>
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(6);
    private const string Make = "make", In = "in", Again = "again";
    internal static string Cookie(string what) => "__Host-foyer.passkey-" + what;

    /// <summary>What a browser is given to make one for this account, as JSON.</summary>
    public async Task<string> AskToMakeAsync(HttpContext context, Account account)
    {
        var asked = await handler.MakeCreationOptionsAsync(new PasskeyUserEntity { Id = account.Id.ToString(), Name = account.Username ?? account.Name, DisplayName = account.Name }, context);
        Keep(context, Make, asked.AttestationState);
        return asked.CreationOptionsJson;
    }

    /// <summary>Adds the one the browser made, in the caller's transaction if there is one. False when it isn't good, was made for another account, or they have enough.</summary>
    public async Task<bool> AddAsync(HttpContext context, Account account, string answer, string? name, CancellationToken ct)
    {
        if (await TakeAsync(context, Make, ct) is not { } state) return false;
        var made = await handler.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = context, CredentialJson = answer, AttestationState = state });
        if (!made.Succeeded || made.UserEntity.Id != account.Id.ToString())
        {
            Refused(made.Failure);
            return false;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        // One at a time, so that two at once can't be the eleventh.
        if (await db.Accounts.AsNoTracking().Where(a => a.Id == account.Id).ForUpdate().FirstOrDefaultAsync(ct) is null || await db.Passkeys.CountAsync(p => p.AccountId == account.Id, ct) >= Most) return false;
        made.Passkey.Name = name;
        if (!(await accounts.AddOrUpdatePasskeyAsync(account, made.Passkey)).Succeeded) return false;
        if (transaction is not null) await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>What a browser is given to sign in with any passkey it has, as JSON. It names nobody, so there's nothing in it about who has an account.</summary>
    public async Task<string> AskToSignInAsync(HttpContext context)
    {
        var asked = await handler.MakeRequestOptionsAsync(null, context);
        Keep(context, In, asked.AssertionState);
        return asked.RequestOptionsJson;
    }

    /// <summary>Whose it is. Null when the answer isn't good, for whatever reason.</summary>
    public async Task<Account?> SignInAsync(HttpContext context, string answer, CancellationToken ct)
    {
        return await TakeAsync(context, In, ct) is { } state ? await AnsweredAsync(context, state, answer, ct) : null;
    }

    private async Task<Account?> AnsweredAsync(HttpContext context, string state, string answer, CancellationToken ct)
    {
        var given = await handler.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = answer, AssertionState = state });
        if (!given.Succeeded)
        {
            Refused(given.Failure);
            return null;
        }

        var (id, count, backedUp, now) = (given.Passkey.CredentialId, (long)given.Passkey.SignCount, given.Passkey.IsBackedUp, clock.GetUtcNow());
        // How often it has been used, which shows up a copied one, and when last. Only on the one that's there: Identity's own way adds it again when it was removed meanwhile, and a stolen phone
        // would have it back. And never to fewer than another sign-in has just written.
        return await db.Passkeys.Where(p => p.Id == id && p.AccountId == given.User.Id && (p.SignCount < count || (p.SignCount == 0 && count == 0)))
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.SignCount, count).SetProperty(x => x.BackedUp, backedUp).SetProperty(x => x.UsedAt, now), ct) == 1 ? given.User : null;
    }

    /// <summary>What a browser is given for somebody to show that it's still them, for one thing they're about to do.</summary>
    /// <param name="context">Theirs.</param>
    /// <param name="account">Who it has to be.</param>
    /// <param name="what">The one thing, so that the answer is good for nothing else.</param>
    public async Task<string> AskAgainAsync(HttpContext context, Account account, string what)
    {
        var asked = await handler.MakeRequestOptionsAsync(account, context);
        Keep(context, Again, what + "\n" + asked.AssertionState);
        return asked.RequestOptionsJson;
    }

    /// <summary>Whether it is. Once for each time it was asked.</summary>
    public async Task<bool> IsStillAsync(HttpContext context, Account account, string what, string answer, CancellationToken ct) =>
        await TakeAsync(context, Again, ct) is { } state && state.StartsWith(what + "\n", StringComparison.Ordinal) && await AnsweredAsync(context, state[(what.Length + 1)..], answer, ct) is { } who && who.Id == account.Id;

    /// <summary>Removes one of theirs, in the caller's transaction. False when it isn't there, or it's their last way in.</summary>
    public async Task<bool> RemoveAsync(Account account, byte[] id, CancellationToken ct)
    {
        // One at a time, so that of their last two, removed at once, one stays.
        await db.Accounts.AsNoTracking().Where(a => a.Id == account.Id).ForUpdate().FirstOrDefaultAsync(ct);
        return await db.Accounts.AnyAsync(a => a.Id == account.Id && (a.PasswordHash != null || db.Passkeys.Any(p => p.AccountId == a.Id && p.Id != id)), ct) && await db.Passkeys.Where(p => p.Id == id && p.AccountId == account.Id).ExecuteDeleteAsync(ct) == 1;
    }

    private ITimeLimitedDataProtector Protector(string what) => keys.CreateProtector("foyer.accounts.passkey.v1", what).ToTimeLimitedDataProtector();

    private void Keep(HttpContext context, string what, string? state) => context.Response.Cookies.Append(Cookie(what), Protector(what).Protect(state ?? "", clock.GetUtcNow() + Lasts), Options(Lasts));

    /// <summary>What was asked in this browser, once.</summary>
    private async Task<string?> TakeAsync(HttpContext context, string what, CancellationToken ct)
    {
        if (context.Request.Cookies[Cookie(what)] is not { Length: > 0 } kept) return null;
        context.Response.Cookies.Delete(Cookie(what), Options(null));
        try
        {
            var state = Protector(what).Unprotect(kept, out var until);
            return until > clock.GetUtcNow() && await spent.OnceAsync("passkey-" + what, state, Lasts, ct) ? state : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static CookieOptions Options(TimeSpan? lasts) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = lasts, IsEssential = true };

    /// <summary>Only what kind of thing was wrong: Identity's words may say an address or an id.</summary>
    private void Refused(PasskeyException? why) => log.LogInformation("A passkey was refused: {Kind}.", (why?.InnerException ?? why)?.GetType().Name ?? "another account's");
}
