using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// The browsers an account has signed in on, each by a random word in a cookie. It opens nothing: it's how the sign-in page can say "Hello, Alex", and how somebody's own phone will be told from a
/// stranger's tries (docs/design/accounts.md, "Waits after wrong tries"). Foyer keeps only the word's hash.
/// </summary>
internal sealed class KnownDevices(AccountsDbContext db, TimeProvider clock)
{
    public const string Cookie = "__Host-foyer.device";

    /// <summary>As long as a browser keeps a cookie, counted from when it was last signed in on.</summary>
    private static readonly TimeSpan Lasts = TimeSpan.FromDays(400);
    private const string Purpose = "device";

    internal static byte[]? HashIn(HttpContext http) => http.Request.Cookies[Cookie] is { Length: > 0 and < 100 } word ? Hashes.Of(Purpose, word) : null;

    /// <summary>They've just signed in here. Whoever's it was before, it's theirs from now on.</summary>
    /// <returns>What it's known by.</returns>
    public async Task<byte[]> RememberAsync(HttpContext http, Account account, CancellationToken ct)
    {
        // A new word each time, so a copy of an old one is good for nothing.
        var (word, now, before) = (WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)), clock.GetUtcNow(), HashIn(http));
        await db.Devices.Where(d => d.Hash == before).ExecuteDeleteAsync(ct);
        var hash = Hashes.Of(Purpose, word);
        await db.BulkInsertAsync([new DeviceEntity { Hash = hash, AccountId = account.Id, UsedAt = now }], ct);
        http.Response.Cookies.Append(Cookie, word, Options(Lasts));
        return hash;
    }

    /// <summary>Whose it is. Null for one Foyer hasn't seen, or that was forgotten.</summary>
    public async Task<Account?> OfAsync(HttpContext http, CancellationToken ct)
    {
        if (HashIn(http) is not { } hash) return null;
        var after = clock.GetUtcNow() - Lasts;
        return await db.Devices.AsNoTracking().Where(d => d.Hash == hash && d.UsedAt > after).Join(db.Accounts.AsNoTracking(), d => d.AccountId, a => a.Id, (_, a) => a).FirstOrDefaultAsync(ct);
    }

    /// <summary>"I'm not Alex": this browser says no name any more.</summary>
    public async Task ForgetAsync(HttpContext http, CancellationToken ct)
    {
        if (HashIn(http) is not { } hash) return;
        await db.Devices.Where(d => d.Hash == hash).ExecuteDeleteAsync(ct);
        http.Response.Cookies.Delete(Cookie, Options(null));
    }

    /// <summary>All of an account's but this one.</summary>
    public Task ForgetOthersAsync(HttpContext http, Account account, CancellationToken ct)
    {
        var here = HashIn(http) ?? [];
        return db.Devices.Where(d => d.AccountId == account.Id && d.Hash != here).ExecuteDeleteAsync(ct);
    }

    public Task TidyAsync(CancellationToken ct)
    {
        var before = clock.GetUtcNow() - Lasts;
        return db.Devices.Where(d => d.UsedAt < before).ExecuteDeleteAsync(ct);
    }

    private static CookieOptions Options(TimeSpan? lasts) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = lasts, IsEssential = true };
}
