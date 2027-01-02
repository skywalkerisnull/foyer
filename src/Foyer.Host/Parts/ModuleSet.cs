namespace Foyer.Host.Parts;

/// <summary>
/// Which parts this container runs, and where the others are. Settings decide, not the build:
/// <c>Modules=foyer,mise</c> runs those here, <c>Remote:prospera=http://prospera:8080</c> passes its requests on.
/// </summary>
public sealed class ModuleSet
{
    /// <summary>The name in <c>Modules</c> for the front: sign-in, Home, people and settings, and passing requests on.</summary>
    public const string Front = "foyer";

    private static readonly string[] Reserved = [Front, "v1", "error", "denied", "people", "settings", "running", "search", "attention", "theme", "health", "home", "mcp", "connect", "account", "sign-in", "welcome", "send", "signin-oidc", "signout", "signout-oidc", "signout-callback-oidc", "notifications", "assistants", "connections", "calendar", "lumen", "weather"];

    /// <summary>"Foyer itself", where something belongs to no part.</summary>
    public const string Home = "home";
    public const string OrderId = "home.parts_order";

    /// <summary>Every setting this image knows, Foyer's own first, with whose it is.</summary>
    public IReadOnlyList<(string Part, Setting Setting)> Settings { get; }

    /// <summary>Whether anything of a part's, a feature or another setting, can be chosen for one of what it looks after.</summary>
    public bool HasSubjects(string part) => Settings.Any(s => s.Part == part && s.Setting.Lowest == SettingLevel.Subject);

    /// <summary>Every part's features, by id, with whose each is.</summary>
    public IReadOnlyDictionary<string, (string Part, Feature Feature)> Features { get; }

    public bool IsFront { get; }
    public IReadOnlyList<IModule> Here { get; }
    public IReadOnlyDictionary<string, Uri> Remote { get; }
    /// <summary>Every part this image has, wherever it runs, in the switcher's order.</summary>
    public IReadOnlyList<ModuleInfo> Known { get; }

    /// <summary>What order to show them in; null when there's only one. A child has the home's: its choices name parts that may be closed to them.</summary>
    public Setting<IReadOnlyList<string>>? Order { get; }

    /// <summary>In someone's own order.</summary>
    public IEnumerable<T> InOrder<T>(IEnumerable<T> all, Func<T, string> idOf, ISettings settings, Whom whom) =>
        Order is null || settings.Get(Order, whom) is not { } order ? all : all.OrderBy(one => order.TakeWhile(id => id != idOf(one)).Count());

    /// <summary>Those Lumen can be turned on for (<see cref="ILumen"/>).</summary>
    public IReadOnlySet<string> WithLumen { get; }

    /// <summary>Everything the parts use a model for, Lumen's chats among them.</summary>
    public IReadOnlyList<ModelUse> ModelUses { get; }

    /// <summary>What Lumen is asked for in a part, which is a use like any other but for who may ask it: only Lumen.</summary>
    public ModelUse? ChatOf(string part) => ModelUses.FirstOrDefault(u => IsChat(u) && PartOf(u) == part);
    public static bool IsChat(ModelUse use) => use.Id.EndsWith(Chat, StringComparison.Ordinal);
    public static string PartOf(ModelUse use) => use.Id[..use.Id.IndexOf('.', StringComparison.Ordinal)];
    internal const string Chat = ".chat";

    private readonly HashSet<string> wide;

    public ModuleSet(IReadOnlyList<IModule> catalogue, IConfiguration configuration)
    {
        Known = [.. catalogue.Select(m => m.Info)];
        wide = [.. catalogue.Where(m => m is IHasCard { Wide: true }).Select(m => m.Info.Id)];
        if (Known.FirstOrDefault(m => Reserved.Contains(m.Id) || ServersOwn.HasSection(m.Id) || !m.Id.All(char.IsAsciiLetterLower)) is { } bad)
        {
            throw new InvalidOperationException($"A part can't be called '{bad.Id}'.");
        }

        var permissions = Known.SelectMany(m => (m.Permissions ?? []).Select(p => (Part: m.Id, p.Id))).ToList();
        if (permissions.FirstOrDefault(p => !p.Id.StartsWith(p.Part + ".", StringComparison.Ordinal) || p.Id.Length > 80) is { Id: { } wrong }) throw new InvalidOperationException($"A permission can't be called '{wrong}': it starts with its part's id and a dot.");
        if (permissions.CountBy(p => p.Id).FirstOrDefault(c => c.Value > 1) is { Key: { } twice }) throw new InvalidOperationException($"Two permissions are called '{twice}'.");

        WithLumen = catalogue.Where(m => m is ILumen && m.Tools.Count > 0).Select(m => m.Info.Id).ToHashSet(StringComparer.Ordinal);
        ModelUses = [.. Known.SelectMany(m => (WithLumen.Contains(m.Id) ? [new ModelUse(m.Id + Chat, "Lumen", $"Lets Lumen look things up in {m.Name} for whoever is asking, and suggest changes for them to press. What it's asked and what it looks up is sent.{(catalogue.First(c => c.Info.Id == m.Id) is ILumen { Sends: { } sends } ? " " + sends : "")}")] : Array.Empty<ModelUse>()).Concat(m.Models ?? []))];
        foreach (var (part, use) in Known.SelectMany(m => (m.Models ?? []).Select(u => (m.Id, u))))
        {
            if (!use.Id.StartsWith(part + ".", StringComparison.Ordinal) || use.Id.Length > 50 || use.Id.EndsWith('.') || !use.Id[(part.Length + 1)..].All(c => char.IsAsciiLetterLower(c) || c == '_')) throw new InvalidOperationException($"A use of a model can't be called '{use.Id}': it's its part's id, a dot, and small letters.");
            if (IsChat(use)) throw new InvalidOperationException($"'{use.Id}' is Lumen's.");
        }

        if (ModelUses.CountBy(u => u.Id).FirstOrDefault(c => c.Value > 1) is { Key: { } again }) throw new InvalidOperationException($"Two uses of a model are called '{again}'.");
        // Only what's allowed, rather than all but what's refused: a key nobody thought of is refused too.
        if (Foyer.Host.Home.HomeSettings.All.Select(s => (Part: Home, s.Key)).Concat(Known.SelectMany(m => (m.Settings ?? []).Select(s => (Part: m.Id, s.Key)))).FirstOrDefault(s => s.Key is not null && !ServersOwn.Allows(s.Part, s.Key)) is { Key: { } theirs }) throw new InvalidOperationException($"'{theirs}' isn't the household's to set.");
        if (Known.Count > 1)
        {
            Order = Setting.Order(OrderId, null, "Order of the parts", "In the switcher and on Home.", [.. Known.Select(m => (m.Id, m.Name))]) with { Lowest = SettingLevel.Person, Group = "How it looks" };
        }

        Settings = [.. Foyer.Host.Home.HomeSettings.All.Concat(Order is null ? [] : [Order]).Select(s => (Home, s)), .. Known.SelectMany(m => (m.Settings ?? []).Concat((m.Models ?? []).Select(Lumen.LumenSettings.ADayOf)).Select(s => (m.Id, s)))];
        foreach (var (part, s) in Settings)
        {
            if (!s.Id.StartsWith(part + ".", StringComparison.Ordinal) || s.Id.Length > 80) throw new InvalidOperationException($"A setting can't be called '{s.Id}': it starts with its part's id and a dot.");
            if (s.Fault is { } fault) throw new InvalidOperationException($"{s.Id} {fault}.");
            if (s.Needs is { } needs && !permissions.Contains((part, needs))) throw new InvalidOperationException($"{s.Id} needs '{needs}', which isn't a permission of its part's.");
            if (Notifications.NotificationSettings.KindOf(s.Id) is not null) throw new InvalidOperationException($"A setting can't be called '{s.Id}': notifications' own end like that.");
        }

        var features = Known.SelectMany(m => (m.Switches ?? []).Select(f => (Part: m.Id, Feature: f))).ToList();
        if (features.FirstOrDefault(f => !f.Feature.Id.StartsWith(f.Part + ".", StringComparison.Ordinal) || f.Feature.Id.Length > 80 || !f.Feature.Id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_')) is { Feature: { } odd }) throw new InvalidOperationException($"A feature can't be called '{odd.Id}': it starts with its part's id and a dot, in lower case.");
        Settings = [.. Settings, .. features.Select(f => (f.Part, (Setting)Foyer.Host.Home.HouseholdFeatures.SettingOf(f.Feature))),
            .. Known.Where(m => m.Calendar is not null).Select(m => (m.Id, (Setting)Calendar.CalendarShown.SettingOf(m))).Append((Home, Calendar.CalendarShown.MovingSetting)),
            .. Known.SelectMany(m => (m.Notifications ?? []).Select(k => (Part: m.Id, Kind: k))).Append((Part: Home, Kind: Assistants.AssistantStore.Asking)).Concat(Notifications.Notifier.OfHome.Select(k => (Part: Home, Kind: k))).SelectMany(k => Notifications.NotificationSettings.Of(Notifications.Notifier.Key(k.Part, k.Kind), k.Kind).Select(s => (k.Part, s)))];
        if (Settings.CountBy(s => s.Setting.Id).Concat(Settings.Where(s => s.Setting.Key is not null).CountBy(s => s.Setting.Key!.ToLowerInvariant())).FirstOrDefault(c => c.Value > 1) is { Key: { } same }) throw new InvalidOperationException($"Two settings are '{same}'.");

        foreach (var kind in Known.SelectMany(m => (m.Calendar?.Kinds ?? []).Where(k => m.Settings?.Contains(k.Shown) != true || k.Shown.Highest != SettingLevel.Person || k.Choose?.StartsWith($"/{m.Id}/", StringComparison.Ordinal) == false)))
        {
            throw new InvalidOperationException($"{kind.Shown.Id} is for the calendar, so it's one of its part's settings and each person's own, and its page is the part's.");
        }

        foreach (var (_, s) in Settings)
        {
            // Whatever it follows is there and can stand in for it, and in the end follows nothing.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var (at, next) = (s, s.Follows); next is not null; next = at.Follows)
            {
                at = Settings.FirstOrDefault(o => o.Setting.Id == next).Setting is { } there && there.Kind == s.Kind ? there : throw new InvalidOperationException($"{s.Id} follows '{next}', and there's none of its kind.");
                if (!seen.Add(next)) throw new InvalidOperationException($"{s.Id} follows itself.");
            }
        }

        // Never taken for the usual, which is mostly on. What it was given isn't said: it could be anything, put there by mistake.
        if (features.Select(f => f.Feature.Key).FirstOrDefault(key => configuration[key] is { } given && !bool.TryParse(given, out _)) is { } neither) throw new InvalidOperationException($"{neither} can only be true or false.");
        Features = features.ToDictionary(f => f.Feature.Id, StringComparer.Ordinal);
        if (Settings.FirstOrDefault(s => s.Setting.Feature is { } its && !(Features.TryGetValue(its, out var found) && found.Part == s.Part)) is { Setting: { } lost }) throw new InvalidOperationException($"{lost.Id} goes with a feature, and its part has no feature called '{lost.Feature}'.");
        foreach (var part in Known)
        {
            if (part.Tabs is [{ Feature: not null }, ..]) throw new InvalidOperationException($"{part.Id}'s first tab is where the switcher goes, so no feature can take it away.");
            foreach (var asked in part.Tabs.SelectMany(t => (t.Under ?? []).Select(u => u.Feature).Append(t.Feature)).Concat((part.Notifications ?? []).Select(n => n.Feature)).OfType<string>())
            {
                if (!Features.TryGetValue(asked, out var found) || found.Part != part.Id) throw new InvalidOperationException($"{part.Id} has no feature called '{asked}'.");
            }
        }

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
