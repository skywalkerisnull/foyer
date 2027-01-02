namespace Foyer.Host.Auth;

/// <summary>OIDC settings (section "Auth"). The provider is configuration (IDN-003): a mock one to develop with, Entra ID at home.</summary>
public sealed class FoyerAuthOptions
{
    public const string Section = "Auth";

    /// <summary>Foyer has accounts of its own (ADR-0029). Without an <see cref="Authority"/>, people sign in with them; with one, they go on signing in there.</summary>
    public bool Own { get; set; }
    /// <summary>The address people open Foyer at, which passkeys belong to. Needed with <see cref="Own"/>.</summary>
    public string PublicUrl { get; set; } = "";
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "foyer-web";
    public string ClientSecret { get; set; } = "";
    /// <summary>A .pfx with its private key, used instead of a secret to prove who Foyer is at the code exchange.</summary>
    public string ClientCertificatePath { get; set; } = "";
    public string ClientCertificatePassword { get; set; } = "";
    /// <summary>Asked for beyond openid and profile. Entra ID needs Foyer's own API scope here, so the token is for Foyer.</summary>
    public string[] Scopes { get; set; } = [];
    /// <summary>With <see cref="Scopes"/> set, the only programs whose tokens the API takes, by client id; none said, Foyer's own. An assistant's isn't one (ADR-0006).</summary>
    public string[] ApiClients { get; set; } = [];
    /// <summary>The assistants that may connect, by client id, with the name people are shown. None said, none may.</summary>
    public Dictionary<string, string> Assistants { get; set; } = [];
    /// <summary>What an assistant asks for, in place of <see cref="Scopes"/>.</summary>
    public string AssistantScope { get; set; } = "";
    /// <summary>The audience API bearer tokens must carry.</summary>
    public string Audience { get; set; } = "foyer-api";
    /// <summary>A session that can't be renewed ends when the sign-in's token does, and never later than this. How long the others last are settings (<see cref="KeptSignIns"/>).</summary>
    public TimeSpan LongestSession { get; set; } = TimeSpan.FromHours(12);
    /// <summary>The longest the provider isn't asked whether somebody may still be signed in, and with what role. Sooner when its tokens end sooner.</summary>
    public TimeSpan AskedAgainAfter { get; set; } = TimeSpan.FromHours(1);
    public bool RequireHttpsMetadata { get; set; } = true;
    public string RoleClaimType { get; set; } = "roles";
    /// <summary>Foyer role to the claim values that grant it (IDN-030). "parent" is what Mise's registration already sends.</summary>
    public Dictionary<string, string[]> RoleMap { get; set; } = new()
    {
        [Roles.Adult] = ["adult", "parent"],
        [Roles.Child] = ["child"],
    };

    public const string OwnAudience = "foyer-api";

    /// <summary>The settings as they're to be read, wherever they are.</summary>
    public static FoyerAuthOptions From(IConfiguration configuration)
    {
        var said = configuration.GetSection(Section).Get<FoyerAuthOptions>() ?? new();
        said.Settle(configuration);
        return said;
    }

    /// <summary>Whether people sign in to Foyer with Foyer's own accounts.</summary>
    public static bool IsOwnProvider(IConfiguration configuration) => configuration.GetValue<bool>(Accounts.AccountsSetup.OwnKey) && string.IsNullOrWhiteSpace(configuration[Section + ":" + nameof(Authority)]);

    /// <summary>Foyer as its own provider's client. What the files say for another provider's isn't for this one.</summary>
    public void Settle(IConfiguration configuration)
    {
        if (!IsOwnProvider(configuration)) return;
        var at = Accounts.AccountsSetup.PublicAddress(configuration);
        (Authority, RequireHttpsMetadata, ClientId, Audience, Scopes, ApiClients) = (at.AbsoluteUri, at.Scheme == "https", Accounts.FoyerItself.ClientId, OwnAudience, [Accounts.ProviderSetup.Scope], []);
        (ClientSecret, ClientCertificatePath, ClientCertificatePassword) = ("", "", "");
    }
}
