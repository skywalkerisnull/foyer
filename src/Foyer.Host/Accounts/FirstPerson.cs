using System.Security.Cryptography;
using System.Text.Json;
using Foyer.Host.Home;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// The first person of a Foyer that runs alone: whoever can type a command on its server (docs/design/accounts.md). Between its pages, what they've said is in a cookie only Foyer can read. Nothing
/// is saved and the code isn't used until their passkey is made: then it's all done together, or none of it is.
/// </summary>
internal sealed class FirstPerson(AccountsDbContext db, AccountManager accounts, OneTimeCodes codes, Passkeys passkeys, PersonDirectory people, IDataProtectionProvider keys, IConfiguration configuration, TimeProvider clock)
{
    internal const string Cookie = "__Host-foyer.first";

    /// <summary>Who they'll be. The ids are made once, so that done again after a failure it's the same person and not a second one.</summary>
    internal sealed record Begun(string Code, Guid Id, string Subject, string Name);

    private ITimeLimitedDataProtector Protector => keys.CreateProtector("foyer.accounts.first.v1").ToTimeLimitedDataProtector();

    /// <summary>Whether there's still to be one.</summary>
    public async Task<bool> IsToComeAsync(CancellationToken ct) => !await db.Accounts.AnyAsync(ct);

    /// <summary>They typed the code. False when it isn't good.</summary>
    public async Task<bool> BeginAsync(HttpContext http, string? typed, CancellationToken ct)
    {
        if (!await codes.IsGoodAsync(OneTimeCodes.First, typed, ct)) return false;
        Keep(http, new(typed!, Guid.NewGuid(), Guid.NewGuid().ToString("N"), ""));
        return true;
    }

    /// <summary>False when it's no name.</summary>
    public bool Name(HttpContext http, Begun begun, string? said)
    {
        if (said?.Trim() is not { Length: > 0 and <= PeopleRules.NameMax } name) return false;
        Keep(http, begun with { Name = name });
        return true;
    }

    public Begun? Of(HttpContext http)
    {
        if (http.Request.Cookies[Cookie] is not { Length: > 0 } kept) return null;
        try
        {
            var said = Protector.Unprotect(kept, out var until);
            return until > clock.GetUtcNow() ? JsonSerializer.Deserialize<Begun>(said) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>What their browser is to make the passkey from.</summary>
    public Task<string> AskAsync(HttpContext http, Begun begun) => passkeys.AskToMakeAsync(http, New(begun));

    /// <summary>The account, its passkey and their place in the home, as its first adult. Null when the code has been used or is over, somebody has an account by now, or the passkey isn't good.</summary>
    public async Task<Account?> MakeAsync(HttpContext http, Begun begun, string answer, string device, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One at a time, so that of two codes, or two who typed the same, one makes the first account and the other finds there is one.
        await db.TakeTurnAsync("accounts.first", ct);
        if (!await IsToComeAsync(ct) || !await codes.TakeAsync(OneTimeCodes.First, begun.Code, ct)) return null;
        var account = New(begun);
        // Whoever can type on the server runs Foyer.
        account.RunsFoyer = true;
        if (!(await accounts.CreateAsync(account)).Succeeded || !await passkeys.AddAsync(http, account, answer, device, ct)) return null;
        // In the home's own tables, by another connection. Before the other is saved: a person nobody can sign in as yet is found again the next time, and an account with no place would be the first one for good.
        await people.FirstAsync(new SignIn(account.Subject, account.Name, true, AccountsSetup.PublicAddress(configuration).AbsoluteUri), ct);
        await transaction.CommitAsync(ct);
        http.Response.Cookies.Delete(Cookie, Options(null));
        return account;
    }

    private Account New(Begun begun) => new() { Id = begun.Id, Subject = begun.Subject, Name = begun.Name, Username = Usernames.From(begun.Name, _ => false), MadeAt = clock.GetUtcNow() };

    private void Keep(HttpContext http, Begun begun) =>
        http.Response.Cookies.Append(Cookie, Protector.Protect(JsonSerializer.Serialize(begun), clock.GetUtcNow() + OneTimeCodes.FirstLasts), Options(OneTimeCodes.FirstLasts));

    private static CookieOptions Options(TimeSpan? lasts) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = lasts, IsEssential = true };
}
