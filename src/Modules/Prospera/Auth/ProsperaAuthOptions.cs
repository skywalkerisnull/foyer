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
    /// <summary>
    /// Says that nothing in the database is about real people. AI assistants with <see cref="MockSignIn"/> need it, because the mock gives anyone an
    /// assistant's token for any name. Never set with a real provider.
    /// </summary>
    public bool InventedData { get; set; }
    /// <summary>
    /// The audience of AI assistants' tokens, never the pages' or the API's. With it Prospera has an MCP server at <c>/mcp</c>
    /// (ADR-0004); empty, it has none.
    /// </summary>
    public string AssistantAudience { get; set; } = "";
    /// <summary>
    /// The scope an assistant asks for, whole as the provider wants it (<c>api://{id}/assistant_read</c>). Its token must have the
    /// part after the last slash.
    /// </summary>
    public string AssistantScope { get; set; } = "";
    /// <summary>The client id assistants connect with. A token issued to any other is refused.</summary>
    public string AssistantClientId { get; set; } = "";
    public bool HasAssistant => !string.IsNullOrWhiteSpace(AssistantAudience);
    public string AssistantScopeName => AssistantScope.Trim()[(AssistantScope.Trim().LastIndexOf('/') + 1)..];
    public bool RequireHttpsMetadata { get; set; } = true;
    /// <summary>The token claim whose values are mapped to Prospera's roles (IDN-030).</summary>
    public string RoleClaimType { get; set; } = "roles";
    /// <summary>Prospera role → the claim values that grant it.</summary>
    public Dictionary<string, string[]> RoleMap { get; set; } = new() { [ProsperaRoles.Member] = ["member"] };
}

public static class ProsperaRoles
{
    /// <summary>One of the household. The only role people have: both may do everything.</summary>
    public const string Member = "member";
    /// <summary>An AI assistant, whoever's it is. Only its own sign-in scheme gives this, and it never comes with "member".</summary>
    public const string Assistant = "assistant";
    /// <summary>The claim type Prospera's own role vocabulary is carried in, distinct from any provider claim.</summary>
    public const string ClaimType = "prospera_role";
}

public static class ProsperaPolicies
{
    /// <summary>Signed in with the member role. Also the fallback for everything not marked public.</summary>
    public const string Member = "member";
    /// <summary>Connected to <c>/mcp</c> with an assistant's own token.</summary>
    public const string Assistant = "assistant";
}
