using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Foyer;

/// <summary>Which sign-in this is, to compare and nothing else (a hash): a phone's offline changes are only sent as the person who made them.</summary>
public static class SignInKey
{
    public static string? Of(ClaimsPrincipal user) =>
        (user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value is { Length: > 0 } subject
            ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("foyer|" + subject)))[..16]
            : null;
}
