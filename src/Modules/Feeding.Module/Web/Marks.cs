using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>How each kind of entry is named and drawn.</summary>
internal static class Marks
{
    public static readonly IReadOnlyList<(EntryKind Kind, string Name)> Kinds =
    [
        (EntryKind.Sleep, "Sleep"), (EntryKind.Feed, "Feeds"), (EntryKind.Nappy, "Nappies"), (EntryKind.Solids, "Solids"), (EntryKind.Meal, "Meals"),
        (EntryKind.Dose, "Medicines"), (EntryKind.Measurement, "Measures"), (EntryKind.Reaction, "Reactions"), (EntryKind.Event, "Events"),
    ];

    public static string Id(TimelineEntry e) => e.Kind.ToString().ToLowerInvariant();
    public static string IconOf(EntryKind kind) => kind switch
    {
        EntryKind.Feed => "feeding", EntryKind.Nappy => "nappy", EntryKind.Sleep => "moon", EntryKind.Dose => "pill", EntryKind.Solids or EntryKind.Meal => "mise", EntryKind.Measurement => "scale", EntryKind.Reaction => "bell", _ => "star",
    };

    public static string IconOf(string kind) => IconOf(System.Enum.Parse<EntryKind>(kind, ignoreCase: true));

    /// <summary>An event's own kind, and a temperature apart from what's weighed and measured.</summary>
    public static string IconOf(TimelineEntry e) => e.Kind == EntryKind.Event ? Of(e.EventCategory).Icon : e.MeasurementKind == MeasurementKind.Temperature ? "thermometer" : IconOf(e.Kind);
    public static string Colour(TimelineEntry e) => Colour(e.Kind == EntryKind.Event ? Of(e.EventCategory).Colour : Id(e));

    /// <summary>A star, a plaster, a syringe or a page, and a colour for each as today's app has them.</summary>
    public static (string Name, string Icon, string Colour) Of(EventCategory kind) => kind switch
    {
        EventCategory.Milestone => ("Milestone", "star", "event"), EventCategory.Health => ("Health", "plaster", "reaction"), EventCategory.Medical => ("Medical", "syringe", "solids"), _ => ("Other", "page", "sleep"),
    };

    /// <summary>Which mark it is on a day's strip (feeding.css).</summary>
    public static string Shape(TimelineEntry e) => $"k-{Id(e)}{(e.Kind == EntryKind.Event ? $" is-{Of(e.EventCategory).Name.ToLowerInvariant()}" : e.MeasurementKind == MeasurementKind.Temperature ? " is-temperature" : "")}";

    /// <summary>
    /// In a word beside its row: what a feed was of, which sort of nappy or event, or a figure measured alone. An amount nobody said comes as 0, and isn't one.
    /// </summary>
    public static string Tag(TimelineEntry e) => e.Kind switch
    {
        EntryKind.Feed => string.Join(", ", e.Detail.Split(" · ").Where(p => p != "0m" && !p.StartsWith("0 ", StringComparison.Ordinal))),
        EntryKind.Nappy => string.Join(", ", new[] { "Wet", "Dirty" }.Where(k => e.Title.StartsWith(k, StringComparison.Ordinal) || e.Title.Contains("· " + k, StringComparison.Ordinal))),
        EntryKind.Event => Of(e.EventCategory).Name,
        EntryKind.Measurement when e.MeasurementKind != MeasurementKind.WeightAndLength => e.Detail,
        _ => "",
    };

    /// <summary>What its tag doesn't say already.</summary>
    public static string Detail(TimelineEntry e) => e.UnderWay ? "Still asleep" : e.Kind == EntryKind.Feed || e.Kind == EntryKind.Measurement && e.MeasurementKind != MeasurementKind.WeightAndLength ? "" : e.Detail;

    /// <summary>A feed's minutes and millilitres, without the names of milks its title has said already.</summary>
    private static string Amounts(TimelineEntry e) => string.Join(", ", e.Detail.Split(" · ").Where(p => p.Length > 0 && p is not ("0m" or "+Vit D"))
        // Of more than one, which is which is said too.
        .Select(p => e.Title.Contains(" + ", StringComparison.Ordinal) ? p : System.Text.RegularExpressions.Regex.Match(p, @"^[\d.,]+(m\b| mL)").Value));

    private static bool Eaten(TimelineEntry e) => e.Kind is EntryKind.Solids or EntryKind.Meal;

    /// <summary>What was eaten at once is one, a meal before the foods beside it. Anything else is by itself.</summary>
    public static IEnumerable<IReadOnlyList<TimelineEntry>> Together(IEnumerable<TimelineEntry> entries)
    {
        var all = entries.ToList();
        // A feed saved with the food, at the very same time, is one line with it, after the food.
        var meals = all.Where(Eaten).GroupBy(e => (e.Time.ToDateTime(), e.Deleted)).ToDictionary(g => g.Key, g => g.First().MealOfDay);
        return all.GroupBy(e => Eaten(e) ? (e.Time.ToDateTime(), e.MealOfDay, EntryKind.Solids, 0)
                : e.Kind == EntryKind.Feed && meals.TryGetValue((e.Time.ToDateTime(), e.Deleted), out var meal) ? (e.Time.ToDateTime(), meal, EntryKind.Solids, 0) : (default, default, e.Kind, e.Id))
            .Select(g => (IReadOnlyList<TimelineEntry>)[.. g.OrderBy(e => e.Kind switch { EntryKind.Meal => 0, EntryKind.Solids => 1, _ => 2 })]);
    }

    /// <summary>What one is called, or all that was eaten at once: "Lunch · Egg, Pear, Formula 60 mL". In a line of several a feed says how much itself, as the line has no room of its own for that.</summary>
    public static string Title(params IReadOnlyList<TimelineEntry> together)
    {
        var first = together[0];
        if (!Eaten(first)) return first.Title;
        // A food's own title says the meal already; a meal's is only its name.
        var before = first.MealOfDay == MealOfDay.Unspecified ? "" : $"{first.MealOfDay} · ";
        return before + string.Join(", ", together.Select(e => e.Kind == EntryKind.Feed && together.Count > 1 ? $"{e.Title} {Amounts(e)}".TrimEnd()
            : before.Length > 0 && e.Title.StartsWith(before, StringComparison.Ordinal) ? e.Title[before.Length..] : e.Title));
    }

    /// <summary>What can be logged, in today's app's order: the tiles on Today and behind the plus.</summary>
    public static readonly IReadOnlyList<(string Kind, string Name, string Icon)> ToLog =
        [("feed", "Feed", "feeding"), ("nappy", "Nappy", "nappy"), ("sleep", "Sleep", "moon"), ("solids", "Solids", "mise"), ("dose", "Medicine", "pill"), ("measurement", "Measure", "scale"), ("event", "Event", "star"), ("reaction", "Reaction", "bell")];

    /// <summary>What a button for one says, where it's by itself.</summary>
    public static string ToLogOne(string kind) => kind switch { "dose" => "Give a medicine", "solids" => "Log solids", "measurement" => "Log a measurement", "event" => "Log an event", _ => $"Log a {NameOf(kind).ToLowerInvariant()}" };

    /// <summary>Which of the timeline's kinds has its colour and its icon.</summary>
    public static string LooksLike(string kind) => kind switch { "medicine" => "dose", "food" or "recipe" or "plan" or "meal" or Sittings.Kind => "solids", _ => kind };
    /// <summary>Each kind's own colour, as today's app has it (feeding.css). Never all that tells one from another.</summary>
    public static string Colour(string kind) => $"--k:var(--k-{(kind == "meal" ? "solids" : kind)})";

    public static string NameOf(string kind) => kind switch { "feed" => "Feed", "nappy" => "Nappy", "sleep" => "Sleep", "dose" => "Dose", "measurement" => "Measurement", "event" => "Event", "solids" => "Solid food", "meal" => "Meal", "reaction" => "Reaction", _ => "" };
}
