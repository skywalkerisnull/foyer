using System.Text.RegularExpressions;
using System.Globalization;

namespace Foyer.Host.Home;

/// <summary>What's kept of a setting, as someone would say it.</summary>
internal static partial class SettingWords
{
    private static readonly (int Of, string Name)[] Times = [(86400, "day"), (3600, "hour"), (60, "minute"), (1, "second")];
    private static readonly (int Of, string Name)[] Sizes = [(1024 * 1024, "MB"), (1024, "KB"), (1, "bytes")];

    public static string Of(SettingKind kind, string value, IEnumerable<(string Value, string Name)>? choices, string measure = "")
    {
        return kind switch
        {
            SettingKind.Flag => value == "true" ? "on" : "off",
            SettingKind.Choice or SettingKind.Weekday => NameOf(value),
            SettingKind.Order => string.Join(", ", value.Split(',').Select(NameOf)),
            SettingKind.Numbers => Counted(value.Replace(",", ", ", StringComparison.Ordinal), measure),
            SettingKind.TimeZone => value.Replace('_', ' '),
            SettingKind.TimeOfDay => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToString(Wording.Time, CultureInfo.InvariantCulture).ToLowerInvariant() : value,
            SettingKind.Duration or SettingKind.Size when Figure(value) is { } n => InUnits(n, Unit(kind, n)),
            SettingKind.Text when value.Length == 0 => "nothing",
            SettingKind.Number => Counted(value, measure),
            _ => value,
        };

        string NameOf(string one) => choices?.FirstOrDefault(c => c.Value == one).Name ?? one;
    }

    /// <summary>"3 days", "1 day", "8% a year".</summary>
    private static string Counted(string value, string measure) => measure.Length == 0 ? value : measure[0] == '%' ? value + measure : $"{value} {(value == "1" && measure.EndsWith('s') ? measure[..^1] : measure)}";

    /// <summary>After what's said of a box: ", in days", ", in % a year", ", a minute".</summary>
    /// <param name="unit">As <see cref="Unit"/> has it, or the setting's own measure, which is already of many.</param>
    public static string In(SettingKind kind, string unit) => unit.Length == 0 ? "" : unit.StartsWith("a ", StringComparison.Ordinal) ? ", " + unit : $", in {unit}{(kind == SettingKind.Duration ? "s" : "")}";

    /// <summary>What's said about a setting, with the home's value of each it names in braces.</summary>
    public static string About(Setting setting, SettingsReader reader) =>
        !setting.Description.Contains('{') ? setting.Description
        : Named().Replace(setting.Description, m => reader.Find(m.Groups[1].Value) is { } named ? Of(named, reader.Work(named, Whom.Home).Value) : m.Value);

    [GeneratedRegex(@"\{([a-z0-9_]+\.[a-z0-9_.]+)\}")]
    private static partial Regex Named();

    public static string Of(Setting setting, string value) => Of(setting.Kind, value, setting.Choices, setting.Measure);

    /// <summary>What it is now: "15 minutes".</summary>
    public static string Of<T>(Setting<T> setting, ISettings settings) where T : notnull => Of(setting, settings.Get(setting) switch
    {
        TimeSpan lasts => ((int)lasts.TotalSeconds).ToString(CultureInfo.InvariantCulture),
        var other => Convert.ToString(other, CultureInfo.InvariantCulture)!,
    });

    /// <summary>All that a level says of a setting: "30, from 5 to 40, fixed". Empty when it says nothing.</summary>
    public static string Of(Setting setting, Said said)
    {
        var words = new List<string>();
        if (said.Value is { } value) words.Add(Of(setting, value));
        if (said.Least is { } least) words.Add("at least " + Limit(setting.Kind, least, setting.Measure));
        if (said.Most is { } most) words.Add("at most " + Limit(setting.Kind, most, setting.Measure));
        if (said.Choices is { } only) words.Add("only " + string.Join(" or ", only.Select(c => Of(setting.Kind, c, setting.Choices))));
        if (said.Locked) words.Add("fixed");
        return string.Join(", ", words);
    }

    /// <summary>A least or a most, which for a time of day is minutes from midnight.</summary>
    public static string Limit(SettingKind kind, int n, string measure = "") => Of(kind, kind == SettingKind.TimeOfDay ? TimeOnly.MinValue.AddMinutes(n).ToString("HH:mm", CultureInfo.InvariantCulture) : n.ToString(CultureInfo.InvariantCulture), null, measure);

    private static string InUnits(int n, (int Of, string Name) unit) => $"{n / unit.Of} {unit.Name}{(Times.Contains(unit) && n / unit.Of != 1 ? "s" : "")}";

    /// <summary>The largest unit that has all of them as whole numbers, so a box can be filled in with one.</summary>
    public static (int Of, string Name) Unit(SettingKind kind, params int[] all) => (kind == SettingKind.Size ? Sizes : Times).First(u => all.All(n => n % u.Of == 0));

    public static int? Figure(string value) => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;
}
