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
        EntryKind.Feed => "drop", EntryKind.Nappy => "box", EntryKind.Sleep => "moon", EntryKind.Dose => "pill", EntryKind.Solids or EntryKind.Meal => "mise", EntryKind.Measurement => "up", EntryKind.Reaction => "bell", _ => "book",
    };

    public static string NameOf(string kind) => kind switch { "feed" => "Feed", "nappy" => "Nappy", "sleep" => "Sleep", "dose" => "Dose", "measurement" => "Measurement", "event" => "Event", "solids" => "Solid food", "meal" => "Meal", "reaction" => "Reaction", _ => "" };
}
