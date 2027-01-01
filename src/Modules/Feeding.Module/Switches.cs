using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module;

/// <summary>
/// What of Feeding can be turned off, for the household or for one child (Foyer's ADR-0012), and what belongs to which. Everything that's of a feature asks here, so a new kind, chart or form
/// that isn't in these lists throws, and a test walks them all. What's off is hidden and takes nothing new; no record is touched, and files taken out still have everything.
/// </summary>
public static class Switches
{
    public const string Feeds = "feeding.feeds", Nappies = "feeding.nappies", Sleep = "feeding.sleep", Medicines = "feeding.medicines", VitaminD = "feeding.vitamin_d", Measurements = "feeding.measurements",
        Solids = "feeding.solids", Formula = "feeding.formula", Breast = "feeding.breast", Expressed = "feeding.expressed", OtherMilk = "feeding.other_milk", Events = "feeding.events", Room = "feeding.room", Camera = "feeding.camera";

    public static IReadOnlyList<Feature> All { get; } =
    [
        new(Feeds, "Feeds", "Breast and bottle, when the last one was, and their charts. Which milks are offered is chosen below.", ForEach: true),
        // Which milks a new feed offers, one beside the other. Off only stops it being offered: what was given stays seen, counted, charted and corrected.
        new(Breast, "Breast", "Offered on a feed, with minutes and attachment. Off, past ones are still seen. With every milk off, breast and expressed are offered: to stop feeds, turn Feeds off.", ForEach: true),
        new(Expressed, "Expressed milk", "Offered on a feed. Off, past ones are still seen.", ForEach: true),
        new(Formula, "Formula", "Formula on a feed, and the guide to how much, which says it for expressed milk too. What's been given still counts in a feed's amounts.", ForEach: true),
        new(OtherMilk, "Other milk", "Cow's, soy, oat, goat or another, on a feed. It counts as having that food. Off, past ones are still seen.", On: false, ForEach: true),
        new(Nappies, "Nappies", "Wet and dirty ones, and when the last was. Off, past ones are hidden too. To stop logging them and still see past ones, leave this on and choose under How nappies are logged.", ForEach: true),
        new(Sleep, "Sleep", "Asleep and awake, and the charts of it. A sleep under way isn't ended by turning this off: the next feed or nappy logged ends it, or you can when it's on again.", ForEach: true),
        new(Medicines, "Medicines", "Which there are, how often each may be given, and every dose. You won't see when a dose is due or was last given.", ForEach: true),
        new(VitaminD, "Vitamin D", "Ticked with a feed, and whether it's been given today. You won't be reminded of it.", ForEach: true),
        new(Measurements, "Measurements", "Weight, length, head and temperature, and growth beside the World Health Organization's standards.", ForEach: true),
        new(Solids, "Solids", "Foods, meals, allergens, the plan and reactions. You won't see warnings about foods there's been a reaction to.", ForEach: true),
        new(Events, "Events", "Firsts, falls, illnesses and appointments.", ForEach: true),
        new(Room, "The baby's room", "How warm it is there. You won't see when it's too warm or too cold, and no readings are kept."),
        new(Camera, "Camera", "The baby's room, live. Who may watch is for each person's own page."),
    ];

    public static string TitleOf(string feature) => All.Single(f => f.Id == feature).Title;

    /// <summary>In Foyer's own words, whoever it's off for: what a refusal says.</summary>
    public static string Says(string feature) => $"{TitleOf(feature)} is turned off in Foyer's settings.";
    public static string SaysOf(string feature, string child) => child.Length == 0 ? Says(feature) : $"{TitleOf(feature)} is turned off for {child} in Foyer's settings.";

    /// <summary>What's on for the child this work is about (<see cref="Feeding.Data.WhoseRecords"/>).</summary>
    public static Used Here(this IFeatures features) => new(features, Feeding.Data.WhoseRecords.Baby);

    /// <summary>What each kind of record or form is of. Null is of none: it can't be turned off.</summary>
    public static IReadOnlyDictionary<string, string?> Kinds { get; } = new Dictionary<string, string?>
    {
        ["feed"] = Feeds, ["nappy"] = Nappies, ["sleep"] = Sleep, ["dose"] = Medicines, ["medicine"] = Medicines, ["measurement"] = Measurements, ["event"] = Events, ["formula"] = Formula,
        ["solids"] = Solids, ["meal"] = Solids, ["sitting"] = Solids, ["reaction"] = Solids, ["food"] = Solids, ["recipe"] = Solids, ["plan"] = Solids,
        ["baby"] = null, ["file"] = null, ["clear"] = null, ["lumen"] = null,
    };

    public static string? OfKind(string kind) => Kinds.TryGetValue(kind, out var feature) ? feature : throw new ArgumentException($"Say in Switches what '{kind}' is of.", nameof(kind));

    public static string Of(EntryKind kind) => kind == EntryKind.Unspecified ? throw new ArgumentException("That's no kind.", nameof(kind)) : OfKind(kind.ToString().ToLowerInvariant())!;

    public static IReadOnlyDictionary<string, string> Charts { get; } = new Dictionary<string, string>
    {
        ["intake"] = Feeds, ["feeds"] = Feeds, ["breastfeeding"] = Feeds, ["sleep"] = Sleep, ["nappies"] = Nappies, ["medicines"] = Medicines, ["temperature"] = Measurements, ["growth"] = Measurements, ["solids"] = Solids, ["nursery"] = Room,
    };

    public static string OfChart(string name) => Charts.TryGetValue(name, out var feature) ? feature : throw new ArgumentException($"Say in Switches what the chart '{name}' is of.", nameof(name));

    /// <summary>What a file is of, for an assistant's look at one. A person's files have everything.</summary>
    public static string? Of(FileKind kind) => kind switch
    {
        FileKind.Feeds => Feeds, FileKind.Nappies => Nappies, FileKind.Sleeps => Sleep, FileKind.Doses => Medicines, FileKind.Measurements => Measurements, FileKind.Events => Events, FileKind.Solids or FileKind.Reactions => Solids,
        FileKind.Everything or FileKind.Workbook => null, _ => throw new ArgumentException($"Say in Switches what a file of {kind} is of.", nameof(kind)),
    };
}

/// <summary>What's on for one child, or for the household when it isn't known which. Off for the household is off for every child, and one child's own switch says nothing of another.</summary>
public sealed class Used(IFeatures features, int? child)
{
    public bool this[string feature] => child is { } id ? features.On(feature, id.ToString(System.Globalization.CultureInfo.InvariantCulture)) : features.On(feature);

    public bool Kind(string kind) => Switches.OfKind(kind) is not { } feature || this[feature];
    public int Count(params IEnumerable<string> some) => some.Count(f => this[f]);
    public bool Any(params IEnumerable<string> some) => some.Any(f => this[f]);

    /// <summary>What an answer about several of them leaves out: said in it, as nothing of a kind isn't the same as not being told.</summary>
    /// <remarks>Never a milk that's only no longer offered: what was had of it is still said.</remarks>
    public IEnumerable<string> Off(params IEnumerable<string> some) => some.Where(f => !this[f] && f is not (Switches.Breast or Switches.Expressed or Switches.OtherMilk));

    /// <summary>The first that's off of what an address, a method or a tool says it's of, or null when it can be used.</summary>
    /// <param name="kind">Of the record in its address, or the chart's name.</param>
    public string? OffIn(IEnumerable<object> says, string? kind = null) => says.Select(s => Needed(s, kind)).FirstOrDefault(any => any.Count > 0 && !Any(any))?[0];

    /// <summary>Whether one child's answer may not be the household's.</summary>
    public static bool MayDiffer(IEnumerable<object> says, string? kind = null) => says.SelectMany(s => Needed(s, kind)).Any(f => Switches.All.Single(a => a.Id == f).ForEach);

    /// <summary>One of these has to be on. A kind there isn't is for whoever was asked to say.</summary>
    private static IReadOnlyList<string> Needed(object said, string? kind) => said switch
    {
        NeedsFeatureAttribute one => [one.Feature],
        AnyFeatureAttribute any => any.Features,
        ByKindAttribute of => (of.Kind ?? kind?.Split('-')[0]) is { } its && Switches.Kinds.GetValueOrDefault(its) is { } feature ? [feature] : [],
        ByChartAttribute => kind is not null && Switches.Charts.GetValueOrDefault(kind) is { } feature ? [feature] : [],
        _ => [],
    };
}

/// <summary>What an address or a method of the API's is of, for what <see cref="NeedsFeatureAttribute"/> doesn't say. Each has one of these or that: a test looks.</summary>
public abstract class OfFeaturesAttribute : Attribute;

/// <summary>Refused only when all of them are off.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AnyFeatureAttribute(params string[] features) : OfFeaturesAttribute
{
    public IReadOnlyList<string> Features { get; } = features;
}

/// <summary>Of the feature of the kind in its address (<see cref="Switches.OfKind"/>), or of the kind a tool is given. Foyer doesn't know it, so Feeding answers for the household too.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ByKindAttribute(string? kind = null) : OfFeaturesAttribute
{
    /// <summary>When its address doesn't say.</summary>
    public string? Kind { get; } = kind;
}

/// <summary>The same for a chart's name.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ByChartAttribute : OfFeaturesAttribute;

/// <summary>Of none, or of several and it leaves out what's off by itself.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class NoFeatureAttribute(string why) : OfFeaturesAttribute
{
    public string Why { get; } = why;
}

/// <summary>
/// Beside a <see cref="NeedsFeatureAttribute"/>: only the household's answer counts here, as what it's about is every child's. One child's switch may not take a food from another, or a reaction
/// of theirs from the question about it.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class EveryChildsAttribute : Attribute;
