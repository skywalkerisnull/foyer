using Foyer.Host.Parts;

namespace Foyer.Host.Auth;

/// <summary>
/// The session's cookie and the forms' by the names they had before 2027, which no browser kept for this one address alone: another site beside it could write them too. What a browser still has is taken as
/// the new one's and given back by its new name, so nobody is signed out (ADR-0020). After <see cref="Until"/> they're nobody's, and this file can go with what uses it.
/// </summary>
internal static class OldCookies
{
    public const string Session = "foyer.session", Form = "foyer.af";

    /// <summary>Nobody stays signed in for more than 90 days without coming back, whatever whoever runs Foyer has chosen, and coming back once is enough. This is twice as long, and more.</summary>
    public static readonly DateTimeOffset Until = new(2027, 8, 1, 0, 0, 0, TimeSpan.Zero);

    private const string Item = "foyer.old-session";

    /// <summary>In every session that was ever given by the new name. Brought by the old one it's somebody else's, put there from a site beside this one to have them signed in as another.</summary>
    public const string Named = "foyer.named";

    /// <summary>Whether this request's session came by its old name, so that it's written again (<see cref="KeptSignIns"/>).</summary>
    public static bool HadSession(HttpContext context) => context.Items.ContainsKey(Item);

    /// <summary>Before anything reads a cookie, in every container.</summary>
    public static void UseOldCookies(this WebApplication app)
    {
        // Foyer's own accounts came after the old names: with them, one that comes by its old name was put there by somebody else.
        var (clock, own) = (app.Services.GetRequiredService<TimeProvider>(), FoyerAuthOptions.IsOwnProvider(app.Configuration));
        app.Use((context, next) =>
        {
            var cookies = context.Request.Cookies;
            var old = cookies.Keys.Where(k => k == Form || IsSession(k)).ToList();
            if (old.Count == 0) return next(context);
            var (taken, newSession, newForm) = (!own && clock.GetUtcNow() < Until, cookies.Keys.Any(k => k.StartsWith(AuthSetup.SessionCookie, StringComparison.Ordinal)), cookies.ContainsKey(PartsGateway.FormCookie));
            // The new one goes first. An old one beside it may be anybody's.
            var (session, form) = (taken && !newSession && old.Any(IsSession), taken && !newForm ? cookies[Form] : null);
            context.Request.Headers.Cookie = Renamed(context.Request.Headers.Cookie.ToString(), session, form is not null);
            if (session) context.Items[Item] = true;
            context.Response.OnStarting(() =>
            {
                // What's the same for everybody is kept by others on the way.
                if (context.Response.Headers.CacheControl.ToString().Contains("public", StringComparison.Ordinal)) return Task.CompletedTask;
                var said = context.Response.Headers.SetCookie.ToList();
                if (form is not null && !said.Any(c => c!.StartsWith(PartsGateway.FormCookie + "=", StringComparison.Ordinal)))
                    context.Response.Cookies.Append(PartsGateway.FormCookie, form, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });
                // The session's only once it has its new name, or has ended: an answer that never looked at it changes nothing.
                var written = !session || said.Any(c => c!.StartsWith(AuthSetup.SessionCookie, StringComparison.Ordinal));
                foreach (var name in old.Where(n => n == Form || written)) context.Response.Cookies.Delete(name, new() { Secure = true, HttpOnly = true, Path = "/" });
                return Task.CompletedTask;
            });
            return next(context);
        });
    }

    /// <summary>It, or a piece of one too long for a single cookie: "foyer.sessionC1".</summary>
    private static bool IsSession(string name) => name == Session || (name.StartsWith(Session + "C", StringComparison.Ordinal) && name[(Session.Length + 1)..].All(char.IsAsciiDigit));

    /// <summary>The header with the old names made new, or left out. Nothing else of it is touched, as the values are as the browser sent them.</summary>
    internal static string Renamed(string header, bool session, bool form) => string.Join("; ", header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(one =>
    {
        var name = one.Split('=', 2)[0].TrimEnd();
        return name == Form ? form ? PartsGateway.FormCookie + one[name.Length..] : null
            : IsSession(name) ? session ? AuthSetup.SessionCookie + one[Session.Length..] : null : one;
    }).OfType<string>());
}
