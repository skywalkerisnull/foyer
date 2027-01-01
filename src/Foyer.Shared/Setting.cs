using System.Globalization;

namespace Foyer;

public enum SettingKind { Flag, Choice, Number, Text, TimeZone, Duration, TimeOfDay, Weekday, Size, Order, Numbers }

/// <summary>Where something may be set, from whoever runs Foyer down to a phone. A setting ends at a subject or at a person, never both.</summary>
public enum SettingLevel { Platform, Household, Subject, Person, Device }

/// <summary>When a change is in use.</summary>
public enum Takes
{
    /// <summary>At the next read.</summary>
    Live,
    /// <summary>At a worker's next turn: it reads it there, and never once into a timer.</summary>
    NextRound,
    /// <summary>When the container next starts. Until then it reads as it did.</summary>
    Restart,
    /// <summary>It changes what saved records mean, so only its part's own conversion changes it, never a plain write.</summary>
    Converts,
}

/// <summary>
/// One thing that two homes or two people could sensibly set differently, declared once by its part (ADR-0019). Read it with <see cref="ISettings"/> each time it's needed.
/// Never a safety figure, a protection, an agreement, a term of the law or a fact.
/// </summary>
/// <param name="Id">The part's id and a name: "mise.coles". What's chosen is kept by it, so it never changes and is never given to another.</param>
/// <param name="Key">Where it's read in configuration, under the part's own name ("Mise:EatAt"). What the server's files say there goes before <paramref name="Usual"/>. Null when they can't say.</param>
/// <param name="Title">"Shop at Coles".</param>
/// <param name="Description">Another setting's id in braces is said as what the home has of it: "after {mise.eat_at}".</param>
/// <param name="Usual">What we would have fixed, as it's kept.</param>
/// <param name="Choices">For a choice or an order: what's kept, and what it's called.</param>
/// <param name="Least">For a number; for a duration, in seconds; for a time, in minutes from midnight; for a size, in bytes; for numbers, each of them.</param>
/// <param name="Most">The same; for words, how many letters.</param>
public record Setting(string Id, string? Key, string Title, string Description, SettingKind Kind, string Usual, IReadOnlyList<(string Value, string Name)>? Choices = null, int Least = 0, int Most = 200)
{
    /// <summary>How long a value may be, kept.</summary>
    public const int Longest = 500;

    private const string Clock = "HH:mm";
    private const int LastMinute = 24 * 60 - 1;

    public SettingLevel Highest { get; init; } = SettingLevel.Household;
    public SettingLevel Lowest { get; init; } = SettingLevel.Household;
    public Takes Takes { get; init; } = Takes.Live;

    /// <summary>The permission that lets an adult set it for the home; null, and any adult may.</summary>
    public string? Needs { get; init; }
    /// <summary>Whether a child may set their own. An adult may set a child's either way.</summary>
    public bool Children { get; init; }
    /// <summary>Whether a guest may set their own.</summary>
    public bool Guests { get; init; }

    /// <summary>Another setting of the same kind whose value is this one's until somebody sets it: "home.upload_size".</summary>
    public string? Follows { get; init; }
    /// <summary>For a flag: on below only while it's on above.</summary>
    public bool Narrowing { get; init; }
    /// <summary>The device's cookie.</summary>
    public string? Cookie { get; init; }

    /// <summary>One that could shut people out, so a change is tried for ten minutes and goes back unless it's kept from a page loaded after it. Whoever runs Foyer's alone.</summary>
    public bool Risky { get; init; }

    /// <summary>For a figure whose least is nought: at nought, what it's for doesn't happen at all.</summary>
    public bool NoneIsOff { get; init; }

    /// <summary>One that holds even when Foyer is started without what's been chosen: what we'd have fixed could do harm where this home is.</summary>
    public bool HoldsAlways { get; init; }

    /// <summary>The feature of its part's it's no use without. While that's off for the home nothing lists it and nobody changes it; off for one subject, that one's isn't there. What was chosen stays, and holds.</summary>
    public string? Feature { get; init; }

    /// <summary>Its part may have something to say of a change before the home or a subject makes it: <see cref="ISaysWhatChanges"/>.</summary>
    public bool AsksFirst { get; init; }

    /// <summary>
    /// Another figure of the same part's, set at the same levels, that this one is always more than. A change that would leave it otherwise is refused,
    /// whichever of the two it's made to. Read both as if that could still happen: the server's files and limits go round it.
    /// </summary>
    public string? MoreThan { get; init; }

    /// <summary>What a number counts, as it's said after it: "days", or "a minute". With one of them the "s" goes.</summary>
    public string Measure { get; init; } = "";

    /// <summary>What it's listed under on the page.</summary>
    public string Group { get; init; } = "";
    /// <summary>Among the few most people change, shown first. Eight a part at most.</summary>
    public bool Everyday { get; init; }

    /// <summary>Something that's on or off, such as a feature not everyone wants or one still being tried.</summary>
    public static Setting<bool> Flag(string id, string? key, string title, string description, bool on) => new(id, key, title, description, SettingKind.Flag, on ? "true" : "false");

    public static Setting<int> Number(string id, string? key, string title, string description, int usual, int least, int most) =>
        new(id, key, title, description, SettingKind.Number, Text(usual), Least: least, Most: most);

    /// <summary>To the second.</summary>
    public static Setting<TimeSpan> Duration(string id, string? key, string title, string description, TimeSpan usual, TimeSpan least, TimeSpan most) =>
        new(id, key, title, description, SettingKind.Duration, Text(checked((int)usual.TotalSeconds)), Least: checked((int)least.TotalSeconds), Most: checked((int)most.TotalSeconds));

    public static Setting<TimeOnly> TimeOfDay(string id, string? key, string title, string description, TimeOnly usual, TimeOnly? least = null, TimeOnly? most = null) =>
        new(id, key, title, description, SettingKind.TimeOfDay, usual.ToString(Clock, CultureInfo.InvariantCulture), Least: Minutes(least ?? TimeOnly.MinValue), Most: Minutes(most ?? new(23, 59)));

    public static Setting<DayOfWeek> Weekday(string id, string? key, string title, string description, DayOfWeek usual) => new(id, key, title, description, SettingKind.Weekday, usual.ToString(), Days);

    /// <summary>In bytes.</summary>
    public static Setting<int> Size(string id, string? key, string title, string description, int usual, int least, int most) => new(id, key, title, description, SettingKind.Size, Text(usual), Least: least, Most: most);

    public static Setting<string> Choice(string id, string? key, string title, string description, string usual, IReadOnlyList<(string Value, string Name)> choices) => new(id, key, title, description, SettingKind.Choice, usual, choices);

    public static Setting<string> Words(string id, string? key, string title, string description, string usual, int longest = 200) => new(id, key, title, description, SettingKind.Text, usual, Most: longest);

    public static Setting<string> Zone(string id, string? key, string title, string description, string usual) => new(id, key, title, description, SettingKind.TimeZone, usual);

    /// <summary>All of the choices, in an order. One that's new goes last until somebody moves it.</summary>
    public static Setting<IReadOnlyList<string>> Order(string id, string? key, string title, string description, IReadOnlyList<(string Value, string Name)> choices) =>
        new(id, key, title, description, SettingKind.Order, string.Join(',', choices.Select(c => c.Value)), choices);

    public static Setting<IReadOnlyList<int>> Numbers(string id, string? key, string title, string description, IReadOnlyList<int> usual, int least, int most) =>
        new(id, key, title, description, SettingKind.Numbers, string.Join(',', usual.Select(Text)), Least: least, Most: most);

    /// <summary>By the names browsers know too: not Windows' own, nor a machine's "localtime".</summary>
    public static IReadOnlySet<string> TimeZones { get; } = TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id).Where(id => id.Contains('/') && !id.StartsWith("Etc/", StringComparison.Ordinal)).Append("UTC").ToHashSet(StringComparer.Ordinal);

    private static readonly IReadOnlyList<(string, string)> Days =
        [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday }.Select(d => (d.ToString(), d.ToString()))];

    /// <summary>Whether its value is a figure, so that one too high has a nearest that's allowed.</summary>
    public bool IsFigure => Kind is SettingKind.Number or SettingKind.Duration or SettingKind.TimeOfDay or SettingKind.Size or SettingKind.Numbers;

    /// <summary>The value as it's kept, or null when it can't be one of this setting's.</summary>
    public string? Read(string? value)
    {
        if (value?.Trim() is not { Length: <= Longest } said) return null;
        switch (Kind)
        {
            case SettingKind.Flag: return bool.TryParse(said, out var on) ? on ? "true" : "false" : null;
            case SettingKind.Choice or SettingKind.Weekday: return Choices!.Any(c => c.Value == said) ? said : null;
            case SettingKind.TimeZone: return TimeZones.Contains(said) ? said : null;
            case SettingKind.Text: return said.Length <= Most && !said.Any(char.IsControl) ? said : null;
            case SettingKind.Number or SettingKind.Size: return Figure(said) is { } n && InBounds(n) ? Text(n) : null;
            // The server's files may have it as .NET writes one: "00:15:00".
            case SettingKind.Duration:
                var seconds = said.Contains(':') ? TimeSpan.TryParse(said, CultureInfo.InvariantCulture, out var span) && span.TotalSeconds is > int.MinValue and < int.MaxValue ? (int)span.TotalSeconds : null : Figure(said);
                return seconds is { } s && InBounds(s) ? Text(s) : null;
            // .NET takes "24:00" for midnight, which is the start of a day and not its end.
            case SettingKind.TimeOfDay:
                return TimeOnly.TryParseExact(said, Clock, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) && time.ToString(Clock, CultureInfo.InvariantCulture) == said && InBounds(Minutes(time)) ? said : null;
            case SettingKind.Numbers:
                var all = said.Split(',').Select(Figure).ToList();
                return all.All(n => n is { } one && InBounds(one)) ? string.Join(',', all.Select(n => Text(n!.Value))) : null;
            case SettingKind.Order:
                var known = said.Split(',').Where(v => Choices!.Any(c => c.Value == v)).Distinct(StringComparer.Ordinal).ToList();
                return known.Count == 0 ? null : string.Join(',', known.Concat(Choices!.Select(c => c.Value).Except(known, StringComparer.Ordinal)));
            default: return null;
        }

        bool InBounds(int n) => n >= Least && n <= Most;
    }

    /// <summary>The nearest to a figure that's from <paramref name="least"/> to <paramref name="most"/>; it's kept as one of this setting's.</summary>
    public string Nearest(string kept, int least, int most) => Kind switch
    {
        SettingKind.TimeOfDay => TimeOnly.MinValue.AddMinutes(Math.Clamp(Minutes(TimeOnly.ParseExact(kept, Clock, CultureInfo.InvariantCulture)), least, most)).ToString(Clock, CultureInfo.InvariantCulture),
        _ => string.Join(',', kept.Split(',').Select(n => Text(Math.Clamp(Figure(n)!.Value, least, most)))),
    };

    /// <summary>As configuration has it, for code that still reads it there.</summary>
    public string InConfiguration(string kept) => Kind == SettingKind.Duration ? TimeSpan.FromSeconds(Figure(kept)!.Value).ToString("c", CultureInfo.InvariantCulture) : kept;

    /// <summary>What's kept as what it is.</summary>
    private protected object Value(string kept) => Kind switch
    {
        SettingKind.Flag => kept == "true",
        SettingKind.Number or SettingKind.Size => Figure(kept)!.Value,
        SettingKind.Duration => TimeSpan.FromSeconds(Figure(kept)!.Value),
        SettingKind.TimeOfDay => TimeOnly.ParseExact(kept, Clock, CultureInfo.InvariantCulture),
        SettingKind.Weekday => Enum.Parse<DayOfWeek>(kept),
        SettingKind.Order => (IReadOnlyList<string>)kept.Split(','),
        SettingKind.Numbers => (IReadOnlyList<int>)[.. kept.Split(',').Select(n => Figure(n)!.Value)],
        _ => kept,
    };

    /// <summary>What can be kept and is wrong however it's looked at, or null. Asked as Foyer starts.</summary>
    public string? Fault =>
        Highest > Lowest ? "is set no lower than it's set highest"
        : Highest == SettingLevel.Subject && Lowest > SettingLevel.Subject ? "ends at a subject or at a person, not both"
        : Lowest == SettingLevel.Device && string.IsNullOrEmpty(Cookie) ? "is a device's, so it names its cookie"
        : Risky && Lowest != SettingLevel.Platform ? "is tried before it's kept, so it's whoever runs Foyer's alone"
        : Risky && Takes is (Takes.Restart or Takes.Converts) ? "is tried before it's kept, so it has to be in use at once"
        : Risky && Feature is not null ? "is tried before it's kept, so no feature can take it away meanwhile"
        : AsksFirst && Lowest > SettingLevel.Subject ? "asks what it changes, so it's the home's or a subject's"
        : MoreThan is not null && !IsFigure ? "is more than another, so it's a figure"
        : NoneIsOff && !(IsFigure && Least == 0) ? "is off at nought, so it's a figure that may be that"
        : Least > Most ? "has a least that's more than its most"
        : Kind == SettingKind.TimeOfDay && (Least < 0 || Most > LastMinute) ? "is a time outside a day"
        : Narrowing && Kind != SettingKind.Flag ? "narrows, so it's on or off"
        : (Children || Guests) && Lowest is not (SettingLevel.Person or SettingLevel.Device) ? "isn't anyone's own"
        : Kind is SettingKind.Choice or SettingKind.Order && Choices is not { Count: > 0 } ? "has nothing to choose from"
        : Kind == SettingKind.Order && Choices!.Any(c => c.Value.Contains(',') || c.Value != c.Value.Trim()) ? "has a choice that can't be kept in a list"
        : Read(Usual) != Usual ? $"can't usually be '{Usual}'"
        : null;

    private static int? Figure(string said) => int.TryParse(said, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;
    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static int Minutes(TimeOnly time) => time.Hour * 60 + time.Minute;
}

/// <summary>One whose value is a <typeparamref name="T"/>, which <see cref="ISettings.Get{T}"/> gives. Made by <see cref="Setting"/>'s own methods, so the type is always its kind's.</summary>
public sealed record Setting<T> : Setting
{
    internal Setting(string id, string? key, string title, string description, SettingKind kind, string usual, IReadOnlyList<(string Value, string Name)>? Choices = null, int Least = 0, int Most = 200)
        : base(id, key, title, description, kind, usual, Choices, Least, Most)
    {
    }

    public T Of(string kept) => (T)Value(kept);
}
