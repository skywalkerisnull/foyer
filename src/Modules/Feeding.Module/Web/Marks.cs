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

    /// <summary>What can be logged, in today's app's order: the tiles on Today and behind the plus.</summary>
    public static readonly IReadOnlyList<(string Kind, string Name, string Icon)> ToLog =
        [("feed", "Feed", "feeding"), ("nappy", "Nappy", "nappy"), ("sleep", "Sleep", "moon"), ("solids", "Solids", "mise"), ("dose", "Medicine", "pill"), ("measurement", "Measure", "scale"), ("event", "Event", "star"), ("reaction", "Reaction", "bell")];

    /// <summary>Each kind's own colour, as today's app has it (feeding.css). Never all that tells one from another.</summary>
    public static string Colour(string kind) => $"--k:var(--k-{(kind == "meal" ? "solids" : kind)})";

    public static string NameOf(string kind) => kind switch { "feed" => "Feed", "nappy" => "Nappy", "sleep" => "Sleep", "dose" => "Dose", "measurement" => "Measurement", "event" => "Event", "solids" => "Solid food", "meal" => "Meal", "reaction" => "Reaction", _ => "" };
}
