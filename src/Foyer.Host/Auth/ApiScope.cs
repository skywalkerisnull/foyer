using System.Security.Claims;

namespace Foyer.Host.Auth;

/// <summary>Whether a token was given out for Foyer's API.</summary>
internal static class ApiScope
{
    /// <summary>Whether it was given to one of these programs. A person's token asked for by another program may not even say who they are the same way.</summary>
    public static bool IsFrom(ClaimsPrincipal token, IReadOnlyCollection<string> clients) => ClientOf(token) is { } client && clients.Contains(client, StringComparer.OrdinalIgnoreCase);

    /// <summary>The program it was given to.</summary>
    public static string? ClientOf(ClaimsPrincipal token) => (token.FindFirst("azp") ?? token.FindFirst("appid") ?? token.FindFirst("client_id"))?.Value;

    /// <summary><paramref name="wanted"/> is as asked for at sign-in ("api://…/access_as_user"); a token has only the last part. With none set there's nothing to check.</summary>
    public static bool IsMet(ClaimsPrincipal token, IReadOnlyCollection<string> wanted)
    {
        if (wanted.Count == 0) return true;
        var has = token.FindAll("scp").Concat(token.FindAll("scope")).SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        return wanted.Select(w => w.Trim()).Any(w => has.Contains(w) || has.Contains(w[(w.LastIndexOf('/') + 1)..]));
    }
}
