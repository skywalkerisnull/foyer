using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Reads what <see cref="JobRules"/> works from.</summary>
internal static class TodaysJobs
{
    /// <summary>It goes in as a plant rather than as seed.</summary>
    public static bool Whole(short start) => start is (short)Start.Cutting or (short)Start.Seedling;

    public static async Task<IReadOnlyList<DueJob>> DueAsync(PotagerDbContext db, BoxesNow boxes, GardenConditions conditions, GardenClock clock, Sprayings sprayings, CancellationToken ct)
    {
        var today = clock.Today;
        var beds = await db.Beds.AsNoTracking().OrderBy(b => b.NameKey).ToListAsync(ct);
        var growing = await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null).OrderBy(p => p.ReadyOn).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Plant.Name, p.BedId, p.Bed, p.StartedOn, p.ReadyOn, Picked = db.Harvests.Where(h => h.PlantingId == p.Id).Max(h => (DateOnly?)h.PickedOn) }).ToListAsync(ct);
        var (plants, ticked) = await ToSowAsync(db, conditions.Of(boxes.Weather), seedsToo: false, ct);
        var done = new Dictionary<JobKey, DateOnly>(ticked);
        foreach (var (bed, on) in boxes.Watered) if (new JobKey(JobSort.Water, bed) is var key && !(done.TryGetValue(key, out var last) && last > on)) done[key] = on;
        var areas = await AreaNames.ReadAsync(db, ct);
        var inBed = growing.ToLookup(p => p.BedId);
        var sprayed = await sprayings.NowAsync(ct);

        return JobRules.Due(
            beds.Select(b => new BedToTend(b.Id, b.Name, [.. inBed[b.Id].Select(p => p.Name).Distinct()], b.WaterEveryDays, b.FeedEveryWeeks,
                b.Kind == (short)BedKind.Tree ? b.AddedOn : inBed[b.Id].Select(p => (DateOnly?)p.StartedOn).Min(), areas.Of(b))),
            plants,
            growing.Select(p => new PlantToPick(p.Id, p.Name, p.Bed?.Name, p.ReadyOn, p.Picked, areas.Of(p.Bed), Withholding.On(today, sprayed.ByPlanting[p.Id]))),
            done, today, [.. boxes.All.Values.OrderBy(b => b.Bed.NameKey, StringComparer.Ordinal).Select(b => new BoxToFill(b.Bed.Id, b.Bed.Name, b.Level, areas.Of(b.Bed), b.Last is null, b.Began?.LowFrom is { } low ? TimeZoneInfo.ConvertTime(low, clock.Zone) : null, b.Began?.EmptyFrom))], boxes.Rained,
            await sprayings.ToRepeatAsync(sprayed, areas, ct), sprayings.Ahead, conditions.Times);
    }

    /// <summary>What might be sown, and when each job was last ticked.</summary>
    /// <param name="seedsToo">What there's good seed for as well as what's on the family's list.</param>
    public static async Task<(IReadOnlyList<PlantToSow> Plants, IReadOnlyDictionary<JobKey, DateOnly> Ticked)> ToSowAsync(PotagerDbContext db, Conditions season, bool seedsToo, CancellationToken ct)
    {
        var seeds = seedsToo ? (await db.SeedPackets.AsNoTracking().Include(p => p.Plant).Where(p => p.AmountLeft != (short)SeedLeft.None).ToListAsync(ct)).Where(p => SeedGrpcService.AgeOf(p, season) != Freshness.Old).Select(p => p.PlantId).ToHashSet() : [];
        var plants = await db.Plants.AsNoTracking().Where(p => p.Chosen || seeds.Contains(p.Id)).OrderBy(p => p.NameKey)
            .Select(p => new { Plant = p, Last = db.Plantings.Where(x => x.PlantId == p.Id).Max(x => (DateOnly?)x.StartedOn) }).ToListAsync(ct);
        var ticked = await db.JobTicks.AsNoTracking().GroupBy(t => new { t.Kind, t.About }).Select(g => new { g.Key.Kind, g.Key.About, On = g.Max(t => t.DoneOn) }).ToListAsync(ct);
        return ([.. plants.Select(p => new PlantToSow(p.Plant.Id, p.Plant.Name, Whole(p.Plant.Start), SowingWindow.Of(p.Plant.SowFrom, p.Plant.SowTo), p.Last, p.Plant.SowEveryDays, season.For(p.Plant)))], ticked.ToDictionary(t => new JobKey((JobSort)t.Kind, t.About), t => t.On));
    }
}
