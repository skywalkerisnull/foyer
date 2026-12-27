namespace Prospera.Server.Auth;

/// <summary>
/// How AI assistants would sign in (ADR-0004). Foyer has them off: nothing fills this in from settings, nothing is mapped, and the
/// pages say nothing of it. The people's own sign-in is Foyer's.
/// </summary>
public sealed class ProsperaAuthOptions
{
    public const string Section = "Auth";

    /// <summary>The OIDC issuer, e.g. https://login.microsoftonline.com/{tenant}/v2.0.</summary>
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "foyer-web";
    /// <summary>The audience API bearer tokens must carry.</summary>
    public string Audience { get; set; } = "foyer-api";
    /// <summary>
    /// Says that the provider is the mock one, which signs anyone in and gives no scopes.
    /// </summary>
    public bool MockSignIn { get; set; }
    /// <summary>
    /// Says that nothing in the database is about real people. AI assistants with <see cref="MockSignIn"/> need it, because the mock gives anyone an
    /// assistant's token for any name. Never set with a real provider.
    /// </summary>
    public bool InventedData { get; set; }
    /// <summary>
    /// The audience of AI assistants' tokens, never the pages' or the API's. With it Prospera has an MCP server at <c>/prospera/mcp</c>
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
    /// <summary>The token claim whose values are mapped to Foyer's roles (IDN-030).</summary>
    public string RoleClaimType { get; set; } = "roles";
    /// <summary>Foyer role → the claim values that grant it.</summary>
    public Dictionary<string, string[]> RoleMap { get; set; } = new() { [ProsperaRoles.Member] = ["parent"] };
}

/// <summary>Prospera's names for Foyer's roles. It is for adults, and both may do everything.</summary>
public static class ProsperaRoles
{
    public const string ClaimType = Foyer.Roles.ClaimType;
    public const string Member = Foyer.Roles.Adult;
    /// <summary>An AI assistant, whoever's it is. Only its own sign-in scheme gives this, and it never comes with one of Foyer's roles.</summary>
    public const string Assistant = "assistant";
}

public static class ProsperaPolicies
{
    /// <summary>An adult of the household. A child is refused even if Settings opens Prospera to everyone.</summary>
    public const string Member = "prospera";
    /// <summary>What an adult can give someone or take away (ADR-0007): on every method that changes a record, and every page and form for one. Beside <see cref="Member"/>.</summary>
    public const string Change = "prospera.change";
    public static IReadOnlyList<Permission> Permissions { get; } =
        [new(Change, "Add and change records", "Accounts, transactions, budgets, bills, goals and the forecast. Without it, they can still look at everything.")];
    /// <summary>Connected to <c>/prospera/mcp</c> with an assistant's own token.</summary>
    public const string Assistant = "prospera-assistant";
}
