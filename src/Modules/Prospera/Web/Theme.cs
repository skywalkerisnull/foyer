namespace Prospera.Server.Web;

/// <summary>
/// The colour theme, kept in a cookie and rendered by the server as <c>data-theme</c>, so it needs no script and never
/// flashes. No cookie follows the device.
/// </summary>
internal static class Theme
{
    public const string CookieName = "prospera.theme";
    public const string Auto = "auto";

    /// <summary>The choices, in the order shown.</summary>
    public static readonly IReadOnlyList<string> Choices = [Auto, "light", "dark"];

    public static string FromRequest(HttpRequest request) => Parse(request.Cookies[CookieName]);

    /// <summary>One of <see cref="Choices"/>; anything else is <see cref="Auto"/>.</summary>
    public static string Parse(string? value) => value is "light" or "dark" ? value : Auto;

    public static void Save(HttpContext context, string? value)
    {
        var options = new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, IsEssential = true };
        if (Parse(value) is var theme and not Auto) context.Response.Cookies.Append(CookieName, theme, options);
        else context.Response.Cookies.Delete(CookieName, options);
    }
}
