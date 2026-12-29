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
        new(Wicking, "Wicking boxes", "How much water is left under each box, and when to fill it. Off, a box is watered every so many days like any other bed, and only if it has days set.", AsksFirst: true),
        new(Spraying, "Spraying", "When the weather suits, and what was sprayed. Off, nothing new is recorded, except what was sprayed on a phone that hadn't heard yet. \"No picking until\" and \"check the label\" still show until their days are over, and a spray can still be removed or put right."),
    ];

    /// <summary>For seed kept on a phone that hadn't heard: it happened, so it's saved.</summary>
    public const string SeedKept = "The seed you kept is saved too. Its packet shows when the seed bank is on.";

    /// <summary>In Foyer's own words: what a refusal says.</summary>
    public static string Says(string feature) => $"{All.Single(f => f.Id == feature).Title} is turned off in Foyer's settings.";
}

/// <summary>Turned off, a box is watered by its days. One that has none would be told of by nothing, so it's named first.</summary>
internal sealed class WickingOff(PotagerClient api) : ISaysWhatChanges
{
    public string Module => PotagerModule.Id;

    [Rpc("ListBeds")]
    public async Task<WhatChanges?> GetAsync(ChangeAsked change, ClaimsPrincipal user, CancellationToken ct)
    {
        if (change is not { Setting: Switches.Wicking, Value: "false" }) return null;
        return Of([.. (await api.BedsAsync(ct)).Where(b => b.ReservoirLitres > 0 && b.WaterEveryDays == 0).Select(b => (b.Id, b.Name))], user.May(PotagerPolicies.Plan));
    }

    internal static WhatChanges? Of(IReadOnlyList<(string Id, string Name)> boxes, bool mayEdit) => boxes.Count == 0 ? null
        : new($"Nothing will remind you to water {JobRules.List([.. boxes.Select(b => b.Name)])}: {(boxes.Count == 1 ? "it has" : "they have")} no days set.",
            mayEdit ? boxes.Count == 1 ? $"/potager/beds/{boxes[0].Id}/edit" : "/potager/garden" : null, mayEdit ? boxes.Count == 1 ? "Set its days" : "Set them on each one's page" : null);
}
