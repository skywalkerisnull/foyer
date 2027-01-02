using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Accounts;

/// <summary>What somebody has said between two pages, kept in their own browser and closed with Foyer's keys. Nothing of it is in the database until it's whole, so a stranger who only begins fills no table.</summary>
internal sealed class ClosedCookies(IDataProtectionProvider keys, TimeProvider clock)
{
    public static string Name(string what) => "__Host-foyer." + what;

    public void Keep<T>(HttpContext http, string what, T said, TimeSpan lasts) where T : class =>
        http.Response.Cookies.Append(Name(what), Protector(what).Protect(JsonSerializer.Serialize(said), clock.GetUtcNow() + lasts), Options(lasts));

    /// <summary>Null when there's none, it's over, or it isn't Foyer's.</summary>
    public T? Of<T>(HttpContext http, string what) where T : class
    {
        if (http.Request.Cookies[Name(what)] is not { Length: > 0 } kept) return null;
        try
        {
            var said = Protector(what).Unprotect(kept, out var until);
            return until > clock.GetUtcNow() ? JsonSerializer.Deserialize<T>(said) : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    public static void Forget(HttpContext http, string what) => http.Response.Cookies.Delete(Name(what), Options(null));

    private ITimeLimitedDataProtector Protector(string what) => keys.CreateProtector("foyer.accounts.cookie.v1", what).ToTimeLimitedDataProtector();

    private static CookieOptions Options(TimeSpan? lasts) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = lasts, IsEssential = true };
}
