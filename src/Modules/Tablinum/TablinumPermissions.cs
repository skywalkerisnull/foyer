namespace Tablinum;

/// <summary>What an adult can give someone or take away (ADR-0007).</summary>
public static class TablinumPermissions
{
    public const string Things = "tablinum.things";
    public const string Upkeep = "tablinum.upkeep";
    public const string Done = "tablinum.done";
    public const string Costs = "tablinum.costs";

    public static IReadOnlyList<Permission> All { get; } =
    [
        new(Things, "Change things and their papers", "Add, edit and delete them, and keep manuals and receipts."),
        new(Upkeep, "Set up upkeep", "Jobs and whose they are, bins and their days, consumables, and the trades you call."),
        new(Done, "Finish jobs", "Say a job is done or the bins are out, record a repair, and count what's left.", Everyone: true),
        new(Costs, "See what things cost", "Receipts, and what jobs and repairs cost."),
    ];
}
