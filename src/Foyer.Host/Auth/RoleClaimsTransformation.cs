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
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity )
        {
            return principal;
        }

        if (ours is not null)
        {
            // Foyer's own accounts: whatever a claim says, only the home decides, and what it says now. The one in a browser's cookie is from when that was made.
            var role = identity.FindFirst("sub")?.Value is { } subject ? await ours.OfAsync(subject) : null;
            foreach (var who in principal.Identities) foreach (var claim in who.FindAll(Roles.ClaimType).ToList()) who.RemoveClaim(claim);
            if (role is not null) identity.AddClaim(new Claim(Roles.ClaimType, role));
            return principal;
        }

        if (identity.HasClaim(c => c.Type == Roles.ClaimType)) return principal;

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
