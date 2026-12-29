using System.Security.Claims;
using Potager.Rules;
using Potager.Web;

namespace Potager;

/// <summary>
/// What of the garden can be turned off for the household (docs/adr/0012). What's off is hidden and takes nothing new, and no record is touched. Being off never hides a warning about picking: those stay wherever
/// they show until their days end, with the diary and putting it right behind them.
/// </summary>
public static class Switches
{
    public const string Seeds = "potager.seeds", Map = "potager.map", Wicking = "potager.wicking", Spraying = "potager.spraying";

    public static IReadOnlyList<Feature> All { get; } =
    [
        new(Seeds, "Seed bank", "The packets you have, how old they are, and which to buy. Off, what to plant goes by your own list alone."),
        new(Map, "Garden map", "The garden drawn to scale, seen from above. Off, it's a list of the beds, and what's drawn is kept."),
        new(Wicking, "Wicking boxes", "How much water is left under each box, and when to fill it. Off, a box is watered like any other bed: in Jobs, every so many days, if it has days set and something growing.", AsksFirst: true),
        new(Spraying, "Spraying", "When the weather suits, and what was sprayed. Off, nothing new is recorded, except what was sprayed on a phone that hadn't heard yet. \"No picking until\" and \"check the label\" still show until their days are over, and a spray can still be removed or put right."),
    ];

    /// <summary>For seed kept on a phone that hadn't heard: it happened, so it's saved.</summary>
    public const string SeedKept = "The seed you kept is saved too. Its packet shows when the seed bank is on.";

    /// <summary>Why a plant can't be removed. Seed of it may be where nobody can see it.</summary>
    public static string InUse(IFeatures features) => "It's been planted or picked, or there's seed of it, so it's part of the garden's history. Take it off your list instead."
        + (features.On(Seeds) ? "" : " The seed bank is turned off, so any seed of it doesn't show.");

    /// <summary>In Foyer's own words: what a refusal says.</summary>
    public static string Says(string feature) => $"{All.Single(f => f.Id == feature).Title} is turned off in Foyer's settings.";
}

/// <summary>Turned off, a box is watered as any other bed is. One that wouldn't be is told of by nothing, so it's named first, with why.</summary>
internal sealed class WickingOff(PotagerClient api) : ISaysWhatChanges
{
    /// <param name="Growing">Whether there's anything recorded as growing in it: without, no day is right to water it.</param>
    internal readonly record struct Box(string Id, string Name, bool Days, bool Growing);

    public string Module => PotagerModule.Id;

    [Rpc("ListBeds")]
    public async Task<WhatChanges?> GetAsync(ChangeAsked change, ClaimsPrincipal user, CancellationToken ct)
    {
        if (change is not { Setting: Switches.Wicking, Value: "false" }) return null;
        return Of([.. (await api.BedsAsync(ct)).Where(b => b.ReservoirLitres > 0).Select(b => new Box(b.Id, b.Name, b.WaterEveryDays > 0, b.Growing.Count > 0))], user.May(PotagerPolicies.Plan));
    }

    internal static WhatChanges? Of(IReadOnlyList<Box> boxes, bool mayEdit)
    {
        if (boxes.Count == 0) return null;
        List<Box> undated = [.. boxes.Where(b => !b.Days)], bare = [.. boxes.Where(b => !b.Growing)];
        static string Names(List<Box> some) => JobRules.List([.. some.Select(b => b.Name)]);
        List<string> says = [];
        if (undated.Count > 0) says.Add($"Nothing will remind you to water {Names(undated)}: {(undated.Count == 1 ? "it has" : "they have")} no days set.");
        if (bare.Count > 0) says.Add($"Nothing is recorded as growing in {Names(bare)}, so nothing will remind you to water {(bare.Count == 1 ? "it" : "them")}.");
        says.Add("Watering is only in Jobs: no notification.");
        var (link, title) = !mayEdit ? default
            : undated.Count > 0 ? undated.Count == 1 ? ($"/potager/beds/{undated[0].Id}/edit", "Set its days") : ("/potager/garden", "Set them on each one's page")
            : bare.Count > 0 ? bare.Count == 1 ? ("/potager/plantings/new?bed=" + bare[0].Id, "Record what's in it") : ("/potager/garden", "Record what's in each")
            : default((string?, string?));
        return new(string.Join(' ', says), link, title);
    }
}
