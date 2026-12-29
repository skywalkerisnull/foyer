using System.Text.RegularExpressions;

namespace Foyer.Host.Home;

/// <summary>Why a setting can't be what was asked, the same on the page and from the API: which one, in quotes, and what it can be.</summary>
internal static partial class SettingRefusal
{
    /// <summary>More than this of choices is a list to look through, and not something to read out.</summary>
    private const int Longest = 200;

    /// <summary>Its title in quotes, so that it's seen where it begins and ends. What the title itself quotes is in single ones.</summary>
    public static string Named(string title) => $"\u201c{Quoted().Replace(title, "\u2018$1\u2019")}\u201d";
    public static string Named(Setting setting) => Named(setting.Title);

    /// <summary>For a value that isn't one of the setting's, or isn't within what the levels above allow.</summary>
    /// <param name="setting">With only the choices they may know of (<see cref="OrderSeen"/>).</param>
    /// <param name="at">Where it was to be set.</param>
    public static string Of(Setting setting, string value, Bounds bounds, From at)
    {
        if (bounds.By is not { } by) return $"{Named(setting)} has to be {Needed(setting, value)}.";
        var whose = by >= From.Household && by != at ? "Your home allows"
            : by == at ? "Its limits are"
            : at == From.Platform ? "The server's files allow"
            : "Whoever runs Foyer allows";
        return $"{Named(setting)} can't be that here. {whose} {(setting.IsFigure ? Range(setting, bounds.Least, bounds.Most) : Choices(setting, bounds.Choices!) ?? "only some of its choices")}.";
    }

    /// <summary>For limits outside what the setting could be.</summary>
    public static string Limits(Setting setting) => $"{Named(setting)} can only be limited to {(setting.IsFigure ? "something " + Between(setting) : Choices(setting) ?? "some of its choices")}.";

    private static string Needed(Setting setting, string value) => setting.Kind switch
    {
        SettingKind.Flag => "on or off",
        SettingKind.Choice or SettingKind.Weekday => Choices(setting) ?? "one of its choices",
        SettingKind.Order => (Listed(setting.Choices!.Select(c => c.Name), "and") ?? "all of its choices") + ", in any order",
        SettingKind.TimeZone => "a time zone, such as Australia/Brisbane",
        SettingKind.Text => $"{Math.Min(setting.Most, Setting.Longest)} letters or fewer, on one line",
        SettingKind.TimeOfDay when setting is { Least: 0, Most: LastMinute } => "a time of day, such as 18:30",
        SettingKind.Numbers => $"whole numbers {Between(setting)}, with commas between them",
        // One such as 2.5 may well be between the two.
        SettingKind.Number or SettingKind.Duration or SettingKind.Size when SettingWords.Figure(value.Trim()) is null && !value.Contains(':', StringComparison.Ordinal) => "a whole number, " + Between(setting),
        _ => Between(setting),
    };

    private const int LastMinute = 24 * 60 - 1;

    private static string Between(Setting setting) => (setting.Least == setting.Most ? "" : "from ") + Range(setting, setting.Least, setting.Most);

    /// <summary>"1 to 30 days", "30 seconds to 1 hour".</summary>
    private static string Range(Setting setting, int least, int most)
    {
        var (from, to) = (SettingWords.Limit(setting.Kind, least, setting.Measure), SettingWords.Limit(setting.Kind, most, setting.Measure));
        if (least == most) return to;
        // What both are of is said once. Nothing at all is of whatever the other is.
        if (setting.Kind is SettingKind.Number or SettingKind.Numbers) from = SettingWords.Limit(SettingKind.Number, least);
        else if (setting.Kind is SettingKind.Duration or SettingKind.Size)
        {
            var (low, high) = (SettingWords.Unit(setting.Kind, least), SettingWords.Unit(setting.Kind, most));
            if (least == 0 || low == high) from = SettingWords.Limit(SettingKind.Number, least / high.Of);
        }

        return $"{from} to {to}";
    }

    private static string? Choices(Setting setting, IReadOnlyList<string>? only = null) => Listed(setting.Choices!.Where(c => only is null || only.Contains(c.Value, StringComparer.Ordinal)).Select(c => c.Name), "or");

    /// <summary>"A, B or C", or null when that's too much to say. Where one has a comma of its own: "Dollars, $; or Pounds, £".</summary>
    private static string? Listed(IEnumerable<string> names, string last)
    {
        var all = names.ToList();
        var between = all.Any(n => n.Contains(',')) ? ";" : "";
        var said = all.Count > 1 ? $"{string.Join(between + (between.Length > 0 ? " " : ", "), all[..^1])}{between} {last} {all[^1]}" : string.Concat(all);
        return said.Length > Longest ? null : said;
    }

    [GeneratedRegex("[\u201c\"]([^\u201c\u201d\"]*)[\u201d\"]")]
    private static partial Regex Quoted();
}
