namespace Foyer.Host.Home;

/// <summary>
/// What was typed for a setting and refused, as its boxes had it, so that it's there to be put right. It comes back in the page's address, so only what can't be saved is ever shown: no link can fill in a box with
/// something that would be.
/// </summary>
/// <param name="Least">The least the home may choose, where whoever runs Foyer says so.</param>
public sealed record TypedSetting(string? Value, string? Least = null, string? Most = null)
{
    /// <summary>More than any box takes.</summary>
    private const int Longest = 200;

    public static TypedSetting? Of(IFormCollection form) => Of(form.TryGetValue("order", out var order) ? string.Join(',', order.ToArray()) : form["value"].LastOrDefault(), form["least"].LastOrDefault(), form["most"].LastOrDefault());

    public static TypedSetting? Of(string? value, string? least, string? most)
    {
        return (Short(value), Short(least), Short(most)) is var (v, l, m) && (v ?? l ?? m) is null ? null : new(v, l, m);

        static string? Short(string? said) => said?.Trim() is { Length: > 0 and <= Longest } kept ? kept : null;
    }

    /// <summary>What to show in its box, or null for what it is.</summary>
    /// <param name="each">How many of what's kept one of the box's is.</param>
    internal string? Box(SettingKind kind, int least, int most, int each = 1) => Value is null ? null : kind switch
    {
        SettingKind.Number or SettingKind.Duration or SettingKind.Size or SettingKind.TimeOfDay => Within(kind, Value, least, most, each) ? null : Value,
        SettingKind.Numbers => Value.Split(',').All(n => Within(SettingKind.Number, n.Trim(), least, most, 1)) ? null : Value,
        // The rest are picked from what there is.
        _ => null,
    };

    /// <summary>An order with one of them twice, as its boxes were.</summary>
    internal string? Order(IEnumerable<string> choices) =>
        Value?.Split(',') is { } said && choices.ToList() is var all && said.Length == all.Count && said.All(all.Contains) && said.Distinct(StringComparer.Ordinal).Count() < said.Length ? Value : null;

    /// <summary>The limits as they were typed, when they can't be.</summary>
    internal (string? Least, string? Most) Limits(SettingKind kind, int least, int most, int each)
    {
        var fine = (Least is null || Within(kind, Least, least, most, each)) && (Most is null || Within(kind, Most, least, most, each)) && !(Figure(kind, Least, each) > Figure(kind, Most, each));
        return fine ? (null, null) : (Least, Most);
    }

    private static bool Within(SettingKind kind, string said, int least, int most, int each) => Figure(kind, said, each) is { } n && n >= least && n <= most;

    private static long? Figure(SettingKind kind, string? said, int each) => said is null ? null
        : kind == SettingKind.TimeOfDay ? TimeOnly.TryParseExact(said, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at.Hour * 60 + at.Minute : null
        : SettingWords.Figure(said) is { } n ? (long)n * each : null;
}
