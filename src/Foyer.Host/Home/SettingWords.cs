using System.Globalization;

namespace Foyer.Host.Home;

/// <summary>What's kept of a setting, as someone would say it.</summary>
internal static class SettingWords
{
    private static readonly (int Of, string Name)[] Times = [(86400, "day"), (3600, "hour"), (60, "minute"), (1, "second")];
    private static readonly (int Of, string Name)[] Sizes = [(1024 * 1024, "MB"), (1024, "KB"), (1, "bytes")];

    public static string Of(SettingKind kind, string value, IEnumerable<(string Value, string Name)>? choices)
    {
        return kind switch
        {
            SettingKind.Flag => value == "true" ? "on" : "off",
            SettingKind.Choice or SettingKind.Weekday => NameOf(value),
            SettingKind.Order => string.Join(", ", value.Split(',').Select(NameOf)),
            SettingKind.Numbers => value.Replace(",", ", ", StringComparison.Ordinal),
            SettingKind.TimeZone => value.Replace('_', ' '),
            SettingKind.TimeOfDay => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant() : value,
            SettingKind.Duration or SettingKind.Size when Figure(value) is { } n => InUnits(n, Unit(kind, n)),
            SettingKind.Text when value.Length == 0 => "nothing",
            _ => value,
        };

        string NameOf(string one) => choices?.FirstOrDefault(c => c.Value == one).Name ?? one;
    }

    private static string InUnits(int n, (int Of, string Name) unit) => $"{n / unit.Of} {unit.Name}{(Times.Contains(unit) && n / unit.Of != 1 ? "s" : "")}";

    /// <summary>The largest unit that has all of them as whole numbers, so a box can be filled in with one.</summary>
    public static (int Of, string Name) Unit(SettingKind kind, params int[] all) => (kind == SettingKind.Size ? Sizes : Times).First(u => all.All(n => n % u.Of == 0));

    public static int? Figure(string value) => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;
}
