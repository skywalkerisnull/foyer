using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Auth;

/// <summary>
/// Maps provider claims to Foyer's role vocabulary by configuration (IDN-030). A user whose claims map
/// to no role gets none, and is therefore denied everything but public endpoints (IDN-032).
/// </summary>
internal sealed class RoleClaimsTransformation(IOptionsMonitor<FoyerAuthOptions> options, HomeRoles? ours = null) : IClaimsTransformation
{
    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity || identity.HasClaim(c => c.Type == Roles.ClaimType))
        {
            return principal;
        }

        if (ours is not null)
        {
            // Foyer's own accounts: whatever a claim says, only the home decides.
            if (identity.FindFirst("sub")?.Value is { } subject && await ours.OfAsync(subject) is { } role) identity.AddClaim(new Claim(Roles.ClaimType, role));
            return principal;
        }

        var o = options.CurrentValue;
        var values = principal.FindAll(o.RoleClaimType).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var (given, granting) in o.RoleMap)
        {
            if (granting.Any(values.Contains))
            {
                identity.AddClaim(new Claim(Roles.ClaimType, given));
            }
        }

        return principal;
    }
}
