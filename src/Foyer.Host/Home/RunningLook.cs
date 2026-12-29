using System.Globalization;
using Foyer.Contracts.Home.V1;
using Kind = Foyer.Contracts.Home.V1.SettingKind;

namespace Foyer.Host.Home;

/// <summary>What the Running Foyer page says of each setting, and what its forms say back. Worked out from what the API answered alone.</summary>
internal static class RunningLook
{
    public const string Page = "/running";

    internal sealed record Group(string Part, IReadOnlyList<RunningSetting> Settings);

    public static IReadOnlyList<Group> Groups(IEnumerable<RunningSetting> settings, SettingsView view, Func<string, string> nameOf) =>
        [.. from s in settings where SettingsLook.Shown(view, IsChanged(s), [s.Title, s.Description, s.Group, nameOf(s.Part), .. s.Choices.Select(c => c.Name)]) group s by s.Part into part select new Group(part.Key, [.. part.OrderBy(s => s.Group, StringComparer.Ordinal)])];

    /// <summary>A part's groups when each is closed: every one has a name to be opened by.</summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<RunningSetting> Settings)> Closed(IReadOnlyList<RunningSetting> settings) =>
        [.. settings.GroupBy(s => s.Group, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key.Length > 0 ? g.Key : g.Count() == settings.Count ? "All of it" : "Other settings", (IReadOnlyList<RunningSetting>)[.. g]))];

    public static bool IsChanged(RunningSetting s) => s.Says is not null || s.Trial is not null;

    public static string Words(RunningSetting s, string value) => SettingsLook.Words(s.Kind, value, s.Choices, s.Measure);

    /// <summary>One line: what it is, and where that came from. What a part keeps itself isn't known here, so it's only said where to look.</summary>
    public static string Now(RunningSetting s) => s.Takes == SettingTakes.Converts ? $"Kept with its part's records: Settings has what it is now. Usually {Words(s, s.BuiltIn)}." : $"{Capital(Words(s, s.Value))}. " + (s.FixedInFiles ? "Fixed by the server's files." : s.Source switch
    {
        SettingSource.Household => "The home's choice.",
        SettingSource.Platform => "Set here.",
        SettingSource.Files => "From the server's files.",
        SettingSource.Followed => "Goes by another setting.",
        _ => "Built in.",
    });

    /// <summary>Everything said of it at each step, for whoever wonders why it's what it is.</summary>
    public static IEnumerable<string> Steps(RunningSetting s)
    {
        yield return $"Built in: {Words(s, s.BuiltIn)}.";
        if (s.HasInFiles) yield return $"The server's files: {Words(s, s.InFiles)}{(s.FixedInFiles ? ", and nothing may change it" : "")}.";
        if (s.Says is { } says) yield return $"Here: {Of(s, says)}.";
        if (s.HasHousehold) yield return $"The home chose: {Words(s, s.Household)}.";
        if (s.HasAfterRestart) yield return $"In use: {Words(s, s.Value)}. After a restart: {Words(s, s.AfterRestart)}.";
        yield return s.Takes switch
        {
            SettingTakes.Restart => "A change is in use when Foyer next starts.",
            SettingTakes.NextRound => "A change is in use at the next turn of what works by it.",
            SettingTakes.Converts => "It changes what's already recorded, so it's changed where those records are.",
            _ => "A change is in use within seconds.",
        };
        if (s.TriedFirst) yield return "It could shut people out, so a change is tried for ten minutes and goes back unless you keep it.";
    }

    /// <summary>One change that was made. Before the first nothing was chosen here, and after it's put back nothing is.</summary>
    public static string Said(PastChange c) => (c.Was.Length, c.Became.Length) is (0, 0) ? "Put back" : c.Was.Length == 0 ? $"Set to {c.Became}" : c.Became.Length == 0 ? $"Put back from {c.Was}" : $"From {c.Was} to {c.Became}";

    private static string Of(RunningSetting s, RunningWord says)
    {
        var kind = (Foyer.SettingKind)((int)s.Kind - 1);
        List<string> words = [];
        if (says.HasValue) words.Add(Words(s, says.Value));
        if (says.HasLeast) words.Add("at least " + SettingWords.Limit(kind, says.Least, s.Measure));
        if (says.HasMost) words.Add("at most " + SettingWords.Limit(kind, says.Most, s.Measure));
        if (says.Choices.Count > 0) words.Add("only " + string.Join(" or ", says.Choices.Select(c => Words(s, c))));
        if (says.Locked) words.Add("fixed");
        return string.Join(", ", words);
    }

    /// <summary>What a limit's box counts, so that every figure in the row is a whole number of them.</summary>
    public static (int Of, string Name) Unit(RunningSetting s) => s.Kind is Kind.Duration or Kind.Size
        ? SettingWords.Unit(s.Kind == Kind.Size ? Foyer.SettingKind.Size : Foyer.SettingKind.Duration, s.Least, s.Most, s.Says is { HasLeast: true } l ? l.Least : s.Least, s.Says is { HasMost: true } m ? m.Most : s.Most) : (1, s.Measure);

    /// <summary>What's said now as the form keeps it, so that a change made since is noticed.</summary>
    public static string Mark(RunningSetting s) => Google.Protobuf.JsonFormatter.Default.Format(s.Says ?? new());

    public static RunningWord Seen(string? mark)
    {
        try
        {
            return Google.Protobuf.JsonParser.Default.Parse<RunningWord>(mark is { Length: > 0 and < 5000 } ? mark : "{}");
        }
        catch (Google.Protobuf.InvalidProtocolBufferException)
        {
            return new();
        }
    }

    /// <summary>What a form says. That a value is only for one that's theirs to choose, or as what it's fixed at, is the API's to say: left out here, it would be lost without a word.</summary>
    public static RunningWord Posted(IFormCollection form)
    {
        var word = new RunningWord { Value = SettingsLook.Posted(form), Locked = form["locked"].LastOrDefault() == "true", Choices = { form["only"].OfType<string>() } };
        // With none left ticked it's refused, and never read as all of them.
        if (form["picks"] == "true" && word.Choices.Count == 0) word.Choices.Add("");
        if (Limit(form, "least") is { } least) word.Least = least;
        if (Limit(form, "most") is { } most) word.Most = most;
        return word;
    }

    private static int? Limit(IFormCollection form, string which)
    {
        if (form[which].LastOrDefault()?.Trim() is not { Length: > 0 } said) return null;
        if (TimeOnly.TryParseExact(said, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return at.Hour * 60 + at.Minute;
        var each = SettingWords.Figure(form["each"].ToString()) ?? 1;
        // What isn't a whole number is refused by the API as outside what it could be, never passed over as if nothing was asked.
        return SettingWords.Figure(said) is { } n && (long)n * each is >= int.MinValue and <= int.MaxValue and var all ? (int)all : int.MinValue;
    }

    private static string Capital(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];
}
