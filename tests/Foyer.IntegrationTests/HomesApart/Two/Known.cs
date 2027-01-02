namespace Foyer.IntegrationTests.HomesApart;

/// <summary>What the two-home test knows isn't as it should be, or can't see, and why. Each list may only get shorter: one that's no longer so fails too.</summary>
internal static class Known
{
    /// <summary>
    /// These let the client name what it adds, and a random id is one key for every home (docs/design/homes-apart.md). One that's another home's is refused, so somebody who already had the id, which can't
    /// be guessed, would learn that it's in use. Nothing else is said, and nothing of theirs is shown or changed.
    /// </summary>
    public static readonly string[] TakenIds =
    [
        "BinService.CreateBin", "ChoreService.CreateChore", "ConsumableService.CountConsumable", "HarvestService.RecordHarvest", "PlantingService.CreatePlanting", "SeedService.AddSeedPackets", "UpkeepService.RecordWork",
        "tool count_consumable", "tool record_house_work",
    ];

    public static bool IsTaken(Ask ask, Answer theirs) => TakenIds.Contains(ask.Name) && (theirs.Code == System.Net.HttpStatusCode.NotFound || theirs.Text.Contains("an id of its own", StringComparison.Ordinal));
}
