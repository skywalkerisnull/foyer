namespace Prospera.Server.Auth;

/// <summary>
/// OIDC settings (section "Auth"). The provider is configuration (IDN-003): the mock provider locally and in tests, Entra ID
/// when live, with no change of code.
/// </summary>
public sealed class ProsperaAuthOptions
{
    public const string Section = "Auth";

    /// <summary>The OIDC issuer, e.g. https://login.microsoftonline.com/{tenant}/v2.0.</summary>
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "prospera-web";
    public string ClientSecret { get; set; } = "";
    /// <summary>
    /// A PKCS#12 (.pfx) certificate with its private key, used instead of <see cref="ClientSecret"/> to prove who Prospera is
    /// at the code exchange (a signed client assertion). Entra ID's preferred credential. Empty: none.
    /// </summary>
    public string ClientCertificatePath { get; set; } = "";
    public string ClientCertificatePassword { get; set; } = "";
    /// <summary>
    /// Scopes asked for at sign-in beyond openid and profile. Entra ID needs Prospera's own API scope here
    /// (<c>api://{client-id}/access_as_user</c>) so the access token the pages forward to <c>/v1</c> is for Prospera, not Graph.
    /// offline_access is never asked for, even when listed: Prospera keeps no refresh token.
    /// </summary>
    public string[] Scopes { get; set; } = [];
    /// <summary>The audience API bearer tokens must carry.</summary>
    public string Audience { get; set; } = "prospera-api";
    /// <summary>
    /// The scope an API bearer token must have (<c>access_as_user</c>). Entra ID gives the id token the same issuer, audience
    /// and roles as the access token; only the access token has scopes.
    /// </summary>
    public string RequiredScope { get; set; } = "";
    /// <summary>
    /// Says that the provider is the mock one, which signs anyone in and gives no scopes. Prospera starts with this or with
    /// <see cref="RequiredScope"/>, never with neither or both, so a real deployment can't leave the scope out by mistake.
    /// </summary>
    public bool MockSignIn { get; set; }
    public bool RequireHttpsMetadata { get; set; } = true;
    /// <summary>The token claim whose values are mapped to Prospera's roles (IDN-030).</summary>
    public string RoleClaimType { get; set; } = "roles";
    /// <summary>Prospera role → the claim values that grant it.</summary>
    public Dictionary<string, string[]> RoleMap { get; set; } = new() { [ProsperaRoles.Member] = ["member"] };
}

public static class ProsperaRoles
{
    /// <summary>One of the household. The only role: both people may do everything.</summary>
    public const string Member = "member";
    /// <summary>The claim type Prospera's own role vocabulary is carried in, distinct from any provider claim.</summary>
    public const string ClaimType = "prospera_role";
}

public static class ProsperaPolicies
{
    /// <summary>Signed in with the member role. Also the fallback for everything not marked public.</summary>
    public const string Member = "member";
}
