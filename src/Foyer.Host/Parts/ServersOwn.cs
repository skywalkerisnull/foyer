using System.Security.Claims;

namespace Foyer.Host.Parts;

/// <summary>
/// What only whoever runs the server says, in its files (ADR-0019). No page changes any of it: Foyer needs it to start, to know who's asking, or to keep something it holds safe.
/// </summary>
internal static class ServersOwn
{
    // Each with all that's under it. The last three are parts' own, from before a part's keys had to be under its name.
    private static readonly string[] Keys =
    [
        "Foyer", "Home:FirstIn", "Modules", "Remote", "Self", "ConnectionStrings", "Auth", "Authentication", "Authorization", "DataProtection", "ForwardedHeaders", "Kestrel", "AllowedHosts", "Urls", "Logging",
        "OTEL_EXPORTER_OTLP_ENDPOINT", "Push", "Microsoft365", "Weather", "Features", Lumen.LumenOptions.Section, Lumen.LumenOptions.SentToKey, Models.ModelList.Section,
        "Camera", "Ecowitt", "Coles",
    ];

    // The one key a part's setting already had elsewhere. What a server's files say of it goes on being read.
    private static readonly (string Part, string Key) FromBefore = ("mise", "Coles:Enabled");

    public static bool Has(string key) => Keys.Any(k => IsUnder(key, k));

    /// <summary>Whether a part could be mistaken for something in the files, and so be let set it.</summary>
    public static bool HasSection(string part) => Keys.Any(k => k.Split(':')[0].Equals(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a setting may have this key. A part's is under the part's own name, so nothing has to be thought of here for it to be refused.</summary>
    public static bool Allows(string part, string key) => part == ModuleSet.Home ? key.Contains(':') && !Has(key) : (part, key) == FromBefore || (IsUnder(key, part) && key.Length > part.Length + 1);

    /// <summary>The people a key names, by what they sign in with, commas between.</summary>
    public static IReadOnlyList<string> Named(IConfiguration configuration, string key) =>
        (configuration[key] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether this adult is one of them. An assistant never is, whoever it asks for.</summary>
    public static bool Names(IConfiguration configuration, string key, ClaimsPrincipal user)
    {
        var named = Named(configuration, key);
        return user.IsAdult() && !user.IsAssistant() && user.Claims.Any(c => c.Type is "preferred_username" or "sub" && named.Contains(c.Value, StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsUnder(string key, string section) => (key + ":").StartsWith(section + ":", StringComparison.OrdinalIgnoreCase);
}
