using System.Globalization;
using Foyer.Contracts.Home.V1;
using Contract = Foyer.Contracts.Home.V1.Setting;
using Kind = Foyer.Contracts.Home.V1.SettingKind;

namespace Foyer.Host.Home;

/// <summary>What someone is looking for among the settings, kept as each is saved.</summary>
/// <param name="Page">The page it's on: Settings, or Running Foyer.</param>
public sealed record SettingsView(string? Search, bool Changed, string Page = "/settings")
{
    public static readonly SettingsView All = new(null, false);

    public bool IsAll => Search is null && !Changed;

    public static SettingsView Of(string? search, string? show) => new(search?.Trim() is { Length: > 0 } said ? said[..Math.Min(said.Length, 80)] : null, show == "changed");

    /// <param name="saved">The id on the page of what was just changed: the address goes to it, so that a browser without JavaScript does too.</param>
    /// <param name="refused">The id of what a change was refused for, where the page says why beside it.</param>
    public string Address(string? error = null, string? saved = null, string? refused = null)
    {
        var said = new List<string>();
        if (Search is { } q) said.Add("q=" + Uri.EscapeDataString(q));
        if (Changed) said.Add("show=changed");
        if (error is not null) said.Add("error=" + Uri.EscapeDataString(error));
        if (saved is not null) said.Add("saved=" + Uri.EscapeDataString(saved));
        if (refused is not null) said.Add("refused=" + Uri.EscapeDataString(refused));
        return (said.Count == 0 ? Page : Page + "?" + string.Join('&', said)) + ((saved ?? refused) is { } at ? "#" + Uri.EscapeDataString(at) : "");
    }
}

/// <summary>Which settings the page shows and what it says of each. It's worked out from what the API answered alone.</summary>
internal static class SettingsLook
{
    /// <summary>Times are said as they are here: "2:31 am".</summary>
    public static CultureInfo Au { get; } = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>As many of a part's as are shown without asking for more.</summary>
    public const int Few = 8;

    /// <param name="First">Shown at once.</param>
    /// <param name="More">Behind "More in Mise (23)".</param>
    /// <param name="Used">Its features: what can be turned off. All of them show, since what's hidden by one is looked for here.</param>
    internal sealed record Group(string Part, IReadOnlyList<Contract> First, IReadOnlyList<Contract> More, IReadOnlyList<Contract> Used);

    public static IReadOnlyList<Group> Groups(IEnumerable<Contract> settings, SettingsView view, Func<string, string> nameOf) =>
    [
        .. from s in settings
           where Shown(view, IsChanged(s), [s.Title, s.Description, s.Group, nameOf(s.Part), .. s.Choices.Select(c => c.Name), .. s.Subjects.Select(o => o.Name)])
           group s by s.Part into part
           let all = part.Where(s => !s.Feature).OrderBy(s => s.Group, StringComparer.Ordinal).ToList()
           let first = !view.IsAll || all.Count <= Few ? all : [.. all.Where(s => s.Everyday).DefaultIfEmpty().OfType<Contract>()]
           let few = first.Count > 0 ? first : [.. all.Take(Few)]
           select new Group(part.Key, few, [.. all.Except(few)], [.. part.Where(s => s.Feature)])
    ];

    /// <summary>A long list, under its groups' names. What has no group comes first, under none, and a short list or one of a single group needs no names.</summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<T> Settings)> Under<T>(IReadOnlyList<T> settings, Func<T, string> groupOf) =>
        settings.Count > Few && settings.Select(groupOf).Distinct(StringComparer.Ordinal).Skip(1).Any()
            ? [.. settings.GroupBy(groupOf, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, (IReadOnlyList<T>)[.. g]))]
            : [("", settings)];

    /// <summary>What's hidden of what they're looking for. Among what was changed it isn't mentioned: it's in use by nobody.</summary>
    public static ILookup<string, HiddenSettings> Hidden(IEnumerable<HiddenSettings> hidden, SettingsView view, Func<string, string> nameOf) =>
        hidden.Where(h => Shown(view, false, [h.Title, h.Subject, nameOf(h.Part), .. h.Settings])).ToLookup(h => h.Part, StringComparer.Ordinal);

    /// <summary>"3 more settings aren't here", or "For Robin, one setting isn't here".</summary>
    public static string Isnt(int many, string subject) => (subject.Length > 0 ? $"For {subject}, " : "") + (many, subject.Length > 0) switch
    {
        (1, true) => "one setting isn't here", (1, false) => "One more setting isn't here", (_, true) => $"{many} settings aren't here", _ => $"{many} more settings aren't here",
    };

    /// <summary>Something was chosen, for the home or for one of what its part looks after.</summary>
    public static bool IsChanged(Contract s) => s.HasChosen || s.Subjects.Any(o => o.HasChosen);

    /// <summary>The id on the page of a setting, or of one subject's row under it.</summary>
    public static string IdOf(string id, string? subject = null) => subject is { Length: > 0 } ? $"{id}-{subject}" : id;

    /// <summary>What's said beside one subject.</summary>
    public static string Where(Contract s, SettingSubject one, TimeZoneInfo zone)
    {
        if (!one.HasChosen) return s.Fixed ? "" : "As for everyone.";
        var by = Changed(one.ChangedBy, one.ChangedAt, zone);
        if (s.Kind == Kind.Flag) return (one.Value == "true" ? "" : "Off. ") + by;
        return one.Chosen == one.Value ? by : $"{Words(s, one.Chosen)} was chosen, and isn't allowed here now. {by}";
    }

    /// <summary>Turned off, or open to others than it was to begin with.</summary>
    public static bool IsChanged(Part p, ModuleInfo info) => !p.On || p.LetInOnly != info.StartsClosed || !p.LetInOnly && p.AdultsOnly != info.AdultsOnly;

    /// <summary>What's said under a part's name. One that isn't as it starts says how it does: it could be so without anyone having chosen it here.</summary>
    public static string Says(Part p, ModuleInfo info) => (p.On && !p.Answering ? "Not running just now" : p.About)
        + (!IsChanged(p, info) ? "" : !p.On ? ". Usually on." : $". Usually {(info.StartsClosed ? "only for those let in" : info.AdultsOnly ? "for adults" : "for everyone")}.");

    /// <summary>The models chosen and the yeses given: none of either is there until somebody says so.</summary>
    public static int Changes(ListModelsResponse models) =>
        (models.Chosen.Length > 0 ? 1 : 0) + models.Parts.Sum(p => (p.Chosen.Length > 0 ? 1 : 0) + p.Uses.Count(u => u.Chosen.Length > 0) + p.Recipients.Count(r => r.Agreed));

    /// <summary>What that section can be found by.</summary>
    public static IEnumerable<string> Says(ListModelsResponse models) =>
        ["AI models", "Which model answers, and who may be sent what", .. models.Models.SelectMany(m => new[] { m.Title, m.SentTo }), .. models.Parts.SelectMany(p => p.Uses.SelectMany(u => new[] { u.Title, u.Description }).Prepend(p.Name))];

    /// <summary>Every word looked for is somewhere in what the page says of it.</summary>
    public static bool Shown(SettingsView view, bool changed, IEnumerable<string> says) => (!view.Changed || changed)
        && (view.Search?.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => says.Any(s => CultureInfo.InvariantCulture.CompareInfo.IndexOf(s, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)) ?? true);

    public static string Words(Contract s, string value) => Words(s.Kind, value, s.Choices, s.Measure);
    public static string Words(Kind kind, string value, IEnumerable<SettingChoice> choices, string measure) => SettingWords.Of((Foyer.SettingKind)((int)kind - 1), value, choices.Select(c => (c.Value, c.Name)), measure);

    /// <summary>Where its value came from, and whatever else someone would wonder at.</summary>
    public static string Where(Contract s, TimeZoneInfo zone)
    {
        var said = new List<string>();
        // What's fixed on and off here is the home's own doing.
        if (s.Fixed && s.Source != SettingSource.Household) said.Add("Fixed by whoever runs Foyer.");
        else
        {
            said.Add(s.Source switch
            {
                SettingSource.Household => Changed(s.ChangedBy, s.ChangedAt, zone) is { Length: > 0 } by ? by : "Set for the home.",
                SettingSource.Platform => "Set by whoever runs Foyer.",
                SettingSource.Files => "As Foyer was set up.",
                SettingSource.Followed => "Goes by another setting until it's changed.",
                _ => "Usual.",
            });
            if (s.HasChosen && s.Chosen != s.Value && Limit(s) is { } limit) said.Add($"{Words(s, s.Chosen)} was chosen. {limit}");
        }

        if (s.HasAfterRestart) said.Add($"In use: {Words(s, s.Value)}. After a restart: {Words(s, s.AfterRestart)}.");
        if (s.Needs.Length > 0) said.Add($"To change it you'd have to be allowed \u201c{s.Needs}\u201d, which an adult can do in People.");
        else if (s.ForEachPerson && !s.Fixed) said.Add("Each person may have their own.");
        return string.Join(' ', said);
    }

    private static string? Limit(Contract s) => s.Kind switch
    {
        Kind.Number or Kind.Duration or Kind.Size when SettingWords.Figure(s.Chosen) is { } n => n > s.Most ? $"The most allowed here is {Words(s, s.Most.ToString(CultureInfo.InvariantCulture))}." : $"The least allowed here is {Words(s, s.Least.ToString(CultureInfo.InvariantCulture))}.",
        Kind.Text => null,
        _ => "That isn't allowed here now.",
    };

    /// <summary>Who to ask, when it isn't as it usually is.</summary>
    public static string Changed(string by, Google.Protobuf.WellKnownTypes.Timestamp? on, TimeZoneInfo zone) => on is not { } at ? ""
        : $"Changed{(by.Length > 0 ? " by " + by : "")} on {TimeZoneInfo.ConvertTime(at.ToDateTimeOffset(), zone).ToString("d MMMM", CultureInfo.GetCultureInfo("en-AU"))}.";

    /// <summary>"Put back to on". Long words are cut short.</summary>
    public static string Back(Contract s) => Words(s, s.UsualValue) is { Length: > 40 } all ? all[..39].TrimEnd() + "…" : Words(s, s.UsualValue);

    /// <summary>What a form says, as the API takes it: an order is a box for each place, and a length of time or a size is a number of the unit shown.</summary>
    public static string Posted(IFormCollection form)
    {
        if (form.TryGetValue("order", out var order)) return string.Join(',', order.ToArray());
        // An unticked switch sends only the "false" before it.
        var value = form["value"].LastOrDefault() ?? "";
        return form.TryGetValue("unit", out var unit) && SettingWords.Figure(unit.ToString()) is { } each && SettingWords.Figure(value.Trim()) is { } n ? ((long)n * each).ToString(CultureInfo.InvariantCulture) : value;
    }
}
