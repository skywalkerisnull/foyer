using System.Globalization;

namespace Foyer;

public enum SettingKind { Flag, Choice, Number, Text, TimeZone }

/// <summary>
/// One thing the household decides, changed on Foyer's settings page and in use everywhere a few seconds later. A part reads it as it reads any
/// other, by its key: <c>configuration["Coles:Enabled"]</c>, or <c>IOptionsSnapshot</c>, never <c>IOptions</c>, which reads once. Few, and never a secret.
/// </summary>
/// <param name="Id">The part's id and a name: "mise.coles". What's chosen is kept by it, so it never changes.</param>
/// <param name="Key">Where it's read in configuration. What the container's own configuration says there is what's usual, else <paramref name="Usual"/>.</param>
/// <param name="Title">"Shop at Coles".</param>
/// <param name="Choices">For a choice: what's kept, and what it's called.</param>
/// <param name="Least">For a number.</param>
/// <param name="Most">For a number; for words, how many letters.</param>
public sealed record Setting(string Id, string Key, string Title, string Description, SettingKind Kind, string Usual, IReadOnlyList<(string Value, string Name)>? Choices = null, int Least = 0, int Most = 200)
{
    /// <summary>Something that's on or off, such as a feature not everyone wants or one still being tried.</summary>
    public static Setting Flag(string id, string key, string title, string description, bool on) => new(id, key, title, description, SettingKind.Flag, on ? "true" : "false");

    public static Setting Number(string id, string key, string title, string description, int usual, int least, int most) =>
        new(id, key, title, description, SettingKind.Number, usual.ToString(CultureInfo.InvariantCulture), Least: least, Most: most);

    /// <summary>By the names browsers know too: not Windows' own, nor a machine's "localtime".</summary>
    public static IReadOnlySet<string> TimeZones { get; } = TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id).Where(id => id.Contains('/') && !id.StartsWith("Etc/", StringComparison.Ordinal)).Append("UTC").ToHashSet(StringComparer.Ordinal);

    /// <summary>The value as it's kept, or null when it can't be one of this setting's.</summary>
    public string? Read(string? value) => value?.Trim() is not { } said ? null : Kind switch
    {
        SettingKind.Flag => bool.TryParse(said, out var on) ? on ? "true" : "false" : null,
        SettingKind.Choice => Choices!.Any(c => c.Value == said) ? said : null,
        SettingKind.Number => int.TryParse(said, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= Least && n <= Most ? n.ToString(CultureInfo.InvariantCulture) : null,
        SettingKind.TimeZone => TimeZones.Contains(said) ? said : null,
        _ => said.Length <= Most && !said.Any(char.IsControl) ? said : null,
    };
}
