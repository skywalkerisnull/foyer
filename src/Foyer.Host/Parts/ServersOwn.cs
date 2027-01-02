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
        "OTEL_EXPORTER_OTLP_ENDPOINT", "Push", "Microsoft365", "Google", "Weather", "Features", Lumen.LumenOptions.Section, Lumen.LumenOptions.SentToKey, Models.ModelList.Section,
        "Files", "Camera", "Ecowitt", "Coles",
    ];

    // The keys a part's setting already had elsewhere. What a server's files say of one goes on being read.
    private static readonly (string Part, string Key)[] FromBefore = [("mise", "Coles:Enabled"), ("feeding", "Ecowitt:PollMinutes")];

    public static bool Has(string key) => Keys.Any(k => IsUnder(key, k));

    /// <summary>Whether a part could be mistaken for something in the files, and so be let set it.</summary>
    public static bool HasSection(string part) => Keys.Any(k => k.Split(':')[0].Equals(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a setting may have this key. A part's is under the part's own name, so nothing has to be thought of here for it to be refused.</summary>
    public static bool Allows(string part, string key) => part == ModuleSet.Home ? key.Contains(':') && !Has(key) : FromBefore.Contains((part, key)) || (IsUnder(key, part) && key.Length > part.Length + 1);

    /// <summary>The people a key names, by what they sign in with, commas between.</summary>
    public static IReadOnlyList<string> Named(IConfiguration configuration, string key) =>
        (configuration[key] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Whether this adult is one of them, by the name they sign in with, or by an id: "oid" is the one Entra gives someone for good, where a name can be changed or handed to somebody else. An assistant never is, whoever it asks for.
    /// With Foyer's own accounts only the subject counts, exactly: a name there is whatever somebody chose (ADR-0029, section 2). Who runs Foyer may also be marked on the account.
    /// </summary>
    public static bool Names(IConfiguration configuration, string key, ClaimsPrincipal user)
    {
        var named = Named(configuration, key);
        if (Auth.FoyerAuthOptions.IsOwnProvider(configuration)) return user.IsAdult() && !user.IsAssistant() && ((user.FindFirst("sub")?.Value is { } subject && named.Contains(subject, StringComparer.Ordinal)) || (key == Home.RunsFoyer.Key && user.HasClaim(Home.RunsFoyer.ClaimType, "true")));
        return user.IsAdult() && !user.IsAssistant() && user.Claims.Any(c => c.Type is "preferred_username" or "sub" or "oid" && named.Contains(c.Value, StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsUnder(string key, string section) => (key + ":").StartsWith(section + ":", StringComparison.OrdinalIgnoreCase);

    /// <summary>What's there for whoever runs Foyer to see. A value is shown only of those marked: for all others it's that there is one, so that nothing secret or a stranger's address is ever on a page.</summary>
    private static readonly (string Key, string Title, bool Shown)[] Told =
    [
        ("Foyer:RunBy", "Who runs Foyer", true), ("Foyer:Fixed", "Settings no page may change", true), (Home.SettingsReader.IgnoreKey, "Start without what's chosen on the pages", true),
        ("Home:FirstIn", "Who may let themselves into a closed part", true), ("Modules", "The parts this container was given", true), ("Remote", "Parts in containers of their own", false),
        ("ConnectionStrings", "The database", false), ("Auth", "Signing in", false), ("DataProtection", "Where sign-in keys are kept", false), ("Files", "Where photos and other files are kept", false), ("ForwardedHeaders", "The proxy in front", false), ("Push", "Notifications to phones", false),
        ("Microsoft365", "Microsoft 365", false), ("Weather", "The weather", false), ("Camera:Gateway", "The camera's own server", false), ("OTEL_EXPORTER_OTLP_ENDPOINT", "Where traces go", false),
    ];

    public static IEnumerable<(string Key, string Title, string Says)> InFiles(IConfiguration configuration) => Told.Select(t => (t.Key, t.Title,
        configuration.GetSection(t.Key).AsEnumerable().All(v => string.IsNullOrWhiteSpace(v.Value)) ? "" : t.Shown && configuration[t.Key] is { Length: > 0 and <= 300 } says ? says : "set"));
}
