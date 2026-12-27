namespace Foyer.Host.Parts;

/// <summary>
/// Which parts this container runs, and where the others are. Settings decide, not the build:
/// <c>Modules=foyer,mise</c> runs those here, <c>Remote:prospera=http://prospera:8080</c> passes its requests on.
/// </summary>
public sealed class ModuleSet
{
    /// <summary>The name in <c>Modules</c> for the front: sign-in, Home, people and settings, and passing requests on.</summary>
    public const string Front = "foyer";

    private static readonly string[] Reserved = [Front, "v1", "error", "denied", "people", "settings", "search", "attention", "theme", "health", "home", "mcp", "signin-oidc", "signout", "signout-oidc", "signout-callback-oidc", "notifications", "assistants"];

    public bool IsFront { get; }
    public IReadOnlyList<IModule> Here { get; }
    public IReadOnlyDictionary<string, Uri> Remote { get; }
    /// <summary>Every part this image has, wherever it runs, in the switcher's order.</summary>
    public IReadOnlyList<ModuleInfo> Known { get; }

    private readonly HashSet<string> wide;

    public ModuleSet(IReadOnlyList<IModule> catalogue, IConfiguration configuration)
    {
        Known = [.. catalogue.Select(m => m.Info)];
        wide = [.. catalogue.Where(m => m is IHasCard { Wide: true }).Select(m => m.Info.Id)];
        if (Known.FirstOrDefault(m => Reserved.Contains(m.Id) || !m.Id.All(char.IsAsciiLetterLower)) is { } bad)
        {
            throw new InvalidOperationException($"A part can't be called '{bad.Id}'.");
        }

        var permissions = Known.SelectMany(m => (m.Permissions ?? []).Select(p => (Part: m.Id, p.Id))).ToList();
        if (permissions.FirstOrDefault(p => !p.Id.StartsWith(p.Part + ".", StringComparison.Ordinal) || p.Id.Length > 80) is { Id: { } wrong }) throw new InvalidOperationException($"A permission can't be called '{wrong}': it starts with its part's id and a dot.");
        if (permissions.CountBy(p => p.Id).FirstOrDefault(c => c.Value > 1) is { Key: { } twice }) throw new InvalidOperationException($"Two permissions are called '{twice}'.");

        Remote = configuration.GetSection("Remote").GetChildren().Where(c => !string.IsNullOrWhiteSpace(c.Value)).ToDictionary(c => c.Key.ToLowerInvariant(), c => new Uri(c.Value!));
        // Nothing said: everything, except what's said to be elsewhere.
        var names = configuration["Modules"] is { Length: > 0 } said
            ? said.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => n.ToLowerInvariant()).ToHashSet()
            : [Front, .. Known.Select(m => m.Id).Where(id => !Remote.ContainsKey(id))];
        foreach (var name in names.Concat(Remote.Keys).Where(n => n != Front && Known.All(m => m.Id != n)))
        {
            throw new InvalidOperationException($"There's no part called '{name}'. This build has: {string.Join(", ", Known.Select(m => m.Id))}.");
        }

        if (names.FirstOrDefault(Remote.ContainsKey) is { } both) throw new InvalidOperationException($"'{both}' is in both Modules and Remote. It runs in one place.");
        IsFront = names.Contains(Front);
        if (!IsFront && Remote.Count > 0) throw new InvalidOperationException($"Only a container with '{Front}' in Modules passes requests on.");
        Here = [.. catalogue.Where(m => names.Contains(m.Info.Id))];
    }

    /// <summary>Whether a part's card goes in Home's wide column.</summary>
    public bool IsWide(string id) => wide.Contains(id);

    public bool IsInstalled(string id) => Remote.ContainsKey(id) || Here.Any(m => m.Info.Id == id);
}
