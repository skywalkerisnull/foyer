using Microsoft.EntityFrameworkCore;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>What was sprayed, as it bears on picking, by planting and by plant.</summary>
/// <param name="Trees">Trees nothing is recorded as planted at: the spray is all there is to say of picking from them.</param>
public sealed record SpraysNow(DateOnly Today, ILookup<Guid, Sprayed> ByPlanting, ILookup<Guid, Sprayed> ByPlant, ILookup<Guid, Sprayed> Trees)
{
    public Held? Of(PlantingEntity p) => p.FinishedOn is null ? Withholding.On(Today, ByPlanting[p.Id]) : null;
    public string Says(PlantingEntity p) => Of(p)?.Says(Today) ?? "";
    public string SaysTree(Guid bed) => Withholding.On(Today, Trees[bed])?.Says(Today) ?? "";

    /// <summary>What was in the way of a harvest the day it was picked. One that doesn't say what it came from may be of any of its plant.</summary>
    public Held? Of(HarvestEntity h) => Withholding.On(h.PickedOn, h.PlantingId is { } planting ? ByPlanting[planting] : ByPlant[h.PlantId], h.RecordedAt);
}

public sealed class Sprayings(PotagerDbContext db, GardenClock clock, ISettings settings)
{
    public int Ahead => settings.Get(GardenSettings.SprayAgain);

    /// <param name="ct">Stops it.</param>
    /// <param name="from">The first day asked about: today, unless it's said.</param>
    public async Task<SpraysNow> NowAsync(CancellationToken ct, DateOnly? from = null)
    {
        // The longest a label's days can be, and those whose days nobody knows.
        var since = GardenClock.At((from ?? clock.Today).AddDays(-367), TimeOnly.MinValue, clock.Zone);
        var plantings = await db.SprayPlantings.AsNoTracking().Where(p => p.Spray.SprayedAt >= since || p.Spray.WithholdingDays == null)
            .Select(p => new { p.PlantingId, p.Planting.PlantId, p.Planting.StartedOn, p.SprayId, p.Spray.ProductId, p.Spray.Product.Name, p.Spray.SprayedAt, p.Spray.WithholdingDays }).ToListAsync(ct);
        var trees = await (from b in db.SprayBeds.AsNoTracking()
                           join s in db.Sprays on b.SprayId equals s.Id
                           where b.Bed.Kind == (short)Contracts.Garden.V1.BedKind.Tree && (s.SprayedAt >= since || s.WithholdingDays == null) && !db.Plantings.Any(p => p.BedId == b.BedId && p.FinishedOn == null)
                           select new { b.BedId, s.Id, s.ProductId, s.Product.Name, s.SprayedAt, s.WithholdingDays }).ToListAsync(ct);
        var all = plantings.Select(p => (p.PlantingId, p.PlantId, Its: Read(p.SprayId, p.ProductId, p.Name, p.SprayedAt, p.WithholdingDays, p.StartedOn))).ToList();
        return new(clock.Today, all.ToLookup(p => p.PlantingId, p => p.Its), all.ToLookup(p => p.PlantId, p => p.Its), trees.ToLookup(t => t.BedId, t => Read(t.Id, t.ProductId, t.Name, t.SprayedAt, t.WithholdingDays, DateOnly.MinValue)));

        Sprayed Read(Guid spray, Guid product, string name, DateTimeOffset at, short? days, DateOnly started) => new(spray, product, name, at, clock.DayOf(at), days, started);
    }

    /// <summary>The latest spray of each product on each thing still growing, when its label says how long to leave before another.</summary>
    internal async Task<IReadOnlyList<SprayToRepeat>> ToRepeatAsync(SpraysNow now, AreaNames areas, CancellationToken ct)
    {
        var every = await db.SprayProducts.AsNoTracking().Where(p => p.ReapplyDays != null && !p.PutAway).ToDictionaryAsync(p => p.Id, p => p.ReapplyDays!.Value, ct);
        if (every.Count == 0) return [];
        Guid[] sprayed = [.. now.ByPlanting.Select(p => p.Key)], trees = [.. now.Trees.Select(t => t.Key)];
        var growing = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.FinishedOn == null && sprayed.Contains(p.Id)).ToListAsync(ct))
            .Select(p => (Where: p.Bed is { } bed ? JobRules.In(bed.Name, areas.Of(bed)) : p.Plant.Name, Its: now.ByPlanting[p.Id]));
        var bare = (await db.Beds.AsNoTracking().Where(b => trees.Contains(b.Id)).ToListAsync(ct)).Select(b => (Where: JobRules.In(b.Name, areas.Of(b)), Its: now.Trees[b.Id]));
        return [.. growing.Concat(bare).SelectMany(g => g.Its.Where(s => s.StartedOn <= s.On && every.ContainsKey(s.ProductId)).GroupBy(s => s.ProductId).Select(s => (g.Where, Last: s.MaxBy(x => x.At)!)))
            .GroupBy(x => x.Last.SprayId).Select(g => (g.First().Last, Where: g.Select(x => x.Where).Distinct().Order(StringComparer.CurrentCulture).ToList()))
            .OrderBy(x => x.Last.At).Select(x => new SprayToRepeat(x.Last.SprayId, x.Last.Product, JobRules.List(x.Where), x.Last.On, Withholding.Clear(x.Last.On, every[x.Last.ProductId])))];
    }

    /// <summary>
    /// Something recorded after its bed was sprayed, and in it since before: the spray covers it as well. Call it with the bed's row held, as recording a spray holds it too, so one of the two always sees the other. One put in after
    /// a spray isn't covered, and neither is one that was in another bed.
    /// </summary>
    public async Task CoverAsync(PlantingEntity planting, CancellationToken ct)
    {
        if (planting.BedId is not { } bed) return;
        var (from, to) = (GardenClock.At(planting.StartedOn, TimeOnly.MinValue, clock.Zone), planting.FinishedOn is { } finished ? GardenClock.At(finished.AddDays(1), TimeOnly.MinValue, clock.Zone) : DateTimeOffset.MaxValue);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO potager.spray_plantings (spray_id, planting_id)
            SELECT s.id, {planting.Id} FROM potager.sprays s JOIN potager.spray_beds b ON b.spray_id = s.id
            WHERE b.bed_id = {bed} AND s.sprayed_at >= {from} AND s.sprayed_at < {to}
            ON CONFLICT DO NOTHING
            """, ct);
    }
}
