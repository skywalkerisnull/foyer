namespace Mise.Server.Web;

/// <summary>How a choice kept on one device (which days the plan shows, the shopping view) is remembered.</summary>
internal static class ChoiceCookie
{
    /// <summary>A year, Lax. HttpOnly: no script reads it, the server renders it.</summary>
    public static CookieOptions Options(bool secure, DateTimeOffset now) => new()
    {
        Expires = now.AddDays(365), SameSite = SameSiteMode.Lax, HttpOnly = true, Path = "/", IsEssential = true, Secure = secure,
    };
}
