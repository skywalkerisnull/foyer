using Microsoft.EntityFrameworkCore;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>A tree that was sprayed. What's recorded as planted at it may be strawberries under it, so the tree is always spoken of by itself as well.</summary>
public sealed record SprayedTree(Guid Bed, string Name, IReadOnlyList<Sprayed> Its);

/// <summary>What was sprayed, as it bears on picking, by planting, by plant and by tree. A tree's own sprays are on whatever is recorded as planted at it as well, however late that was recorded: it's the tree.</summary>
public sealed record SpraysNow(DateOnly Today, ILookup<Guid, Sprayed> ByPlanting, ILookup<Guid, (Sprayed Its, DateOnly? Finished)> ByPlant, IReadOnlyDictionary<Guid, SprayedTree> Trees, ILookup<Guid, (DateOnly From, DateOnly? To)> Growing)
{
    public Held? Of(PlantingEntity p) => p.FinishedOn is null ? Withholding.On(Today, ByPlanting[p.Id]) : null;
    public string Says(PlantingEntity p) => Of(p)?.Says(Today) ?? "";
    public string SaysTree(Guid bed) => Trees.TryGetValue(bed, out var tree) ? Withholding.On(Today, tree.Its)?.Says(Today) ?? "" : "";

    /// <summary>As if there'd been no other spray.</summary>
    public SpraysNow Only(Guid spray) => this with
    {
        ByPlanting = ByPlanting.SelectMany(p => p, (p, s) => (p.Key, Its: s)).Where(p => p.Its.SprayId == spray).ToLookup(p => p.Key, p => p.Its),
        ByPlant = ByPlant.SelectMany(p => p, (p, s) => (p.Key, Its: s)).Where(p => p.Its.Its.SprayId == spray).ToLookup(p => p.Key, p => p.Its),
        Trees = Trees.Where(t => t.Value.Its.Any(s => s.SprayId == spray)).ToDictionary(t => t.Key, t => t.Value with { Its = [.. t.Value.Its.Where(s => s.SprayId == spray)] }),
    };

    /// <summary>Whether what a harvest came from couldn't be picked again now.</summary>
    public bool Withheld(HarvestEntity h)
    {
        ArgumentNullException.ThrowIfNull(h);
        return Picked(new() { PlantId = h.PlantId, PlantingId = h.PlantingId, TreeId = h.TreeId, PickedOn = Today, RecordedAt = DateTimeOffset.MaxValue }) is not null;
    }

    /// <summary>
    /// What was in the way of a harvest the day it was picked, in words; null for nothing. One that doesn't say what it came from may be of any of its plant that was still in, or, when none is recorded as growing anywhere, from any tree.
    /// </summary>
    public string? Picked(HarvestEntity h)
    {
        ArgumentNullException.ThrowIfNull(h);
        if (h.PlantingId is { } planting) return On(ByPlanting[planting])?.Picked(Today);
        if (h.TreeId is { } from) return On(Trees.TryGetValue(from, out var its) ? its.Its : [])?.Picked(Today);
        var held = new[] { On(ByPlant[h.PlantId].Where(s => s.Finished is not { } finished || finished >= h.PickedOn).Select(s => s.Its))?.Picked(Today) }
            .Concat(Trees.Values.Where(_ => !Growing[h.PlantId].Any(p => p.From <= h.PickedOn && (p.To is not { } to || to >= h.PickedOn))).OrderBy(t => t.Name, StringComparer.CurrentCulture).Select(t => On(t.Its)?.PickedPerhaps(t.Name, Today))).OfType<string>().ToList();
        return held.Count == 0 ? null : string.Join(" ", held);

        Held? On(IEnumerable<Sprayed> sprays) => Withholding.On(h.PickedOn, sprays, h.RecordedAt);
    }
}

/// <summary>What a label says of walking on something that was sprayed.</summary>
public sealed record KeptOff(string Name, string Says, KeptOffNow Its);

public sealed class Sprayings(PotagerDbContext db, GardenClock clock, ISettings settings, IFeatures features)
{
    public int Ahead => settings.Get(GardenSettings.SprayAgain);

    /// <param name="ct">Stops it.</param>
    /// <param name="from">The first day asked about: today, unless it's said.</param>
    public async Task<SpraysNow> NowAsync(CancellationToken ct, DateOnly? from = null)
    {
        // The longest a label's days can be, and those whose days nobody knows.
        var since = GardenClock.At((from ?? clock.Today).AddDays(-367), TimeOnly.MinValue, clock.Zone);
        var plantings = await db.SprayPlantings.AsNoTracking().Where(p => p.Spray.SprayedAt >= since || p.Spray.WithholdingDays == null)
            .Select(p => new { p.PlantingId, p.Planting.PlantId, p.Planting.FinishedOn, p.SprayId, p.Spray.ProductId, p.Spray.Product.Name, p.Spray.SprayedAt, p.Spray.WithholdingDays, p.Spray.AskedDays, p.Spray.AskedToCheck }).ToListAsync(ct);
        var trees = (await (from b in db.SprayBeds.AsNoTracking()
                            join s in db.Sprays on b.SprayId equals s.Id
                            where (b.Tree || b.Bed.Kind == (short)Contracts.Garden.V1.BedKind.Tree) && (s.SprayedAt >= since || s.WithholdingDays == null)
                            select new { b.BedId, Tree = b.Bed.Name, s.Id, s.ProductId, s.Product.Name, s.SprayedAt, s.WithholdingDays, s.AskedDays, s.AskedToCheck }).ToListAsync(ct)).ToLookup(t => (t.BedId, t.Tree), t => Read(t.Id, t.ProductId, t.Name, t.SprayedAt, t.WithholdingDays, t.AskedDays, t.AskedToCheck));
        Guid[] beds = [.. trees.Select(t => t.Key.BedId)];
        var at = beds.Length == 0 ? [] : await db.Plantings.AsNoTracking().Where(p => p.BedId != null && beds.Contains(p.BedId.Value)).Select(p => new { p.Id, p.PlantId, BedId = p.BedId!.Value, p.StartedOn, p.FinishedOn }).ToListAsync(ct);
        var all = plantings.Select(p => (p.PlantingId, p.PlantId, p.FinishedOn, Its: Read(p.SprayId, p.ProductId, p.Name, p.SprayedAt, p.WithholdingDays, p.AskedDays, p.AskedToCheck)))
            .Concat(at.SelectMany(p => trees.Where(t => t.Key.BedId == p.BedId).SelectMany(t => t).Where(s => p.FinishedOn is not { } finished || s.On <= finished).Select(s => (PlantingId: p.Id, p.PlantId, p.FinishedOn, Its: s))))
            .DistinctBy(p => (p.PlantingId, p.Its.SprayId)).ToList();
        var first = from ?? clock.Today;
        var growing = beds.Length == 0 ? [] : await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null || p.FinishedOn >= first).Select(p => new { p.PlantId, p.StartedOn, p.FinishedOn }).ToListAsync(ct);
        return new(clock.Today, all.ToLookup(p => p.PlantingId, p => p.Its), all.ToLookup(p => p.PlantId, p => (p.Its, p.FinishedOn)),
            trees.ToDictionary(t => t.Key.BedId, t => new SprayedTree(t.Key.BedId, t.Key.Tree, [.. t])), growing.ToLookup(p => p.PlantId, p => (p.StartedOn, p.FinishedOn)));

        Sprayed Read(Guid spray, Guid product, string name, DateTimeOffset when, short? days, short? asked, bool check) => new(spray, product, name, when, clock.DayOf(when), Withholding.Longer(days, asked), check);
    }

    /// <summary>The latest spray of each product on each thing still growing, when its label says how long to leave before another.</summary>
    internal async Task<IReadOnlyList<SprayToRepeat>> ToRepeatAsync(SpraysNow now, AreaNames areas, CancellationToken ct)
    {
        if (!features.On(Switches.Spraying)) return [];
        var every = await db.SprayProducts.AsNoTracking().Where(p => p.ReapplyDays != null && !p.PutAway).ToDictionaryAsync(p => p.Id, p => p.ReapplyDays!.Value, ct);
        if (every.Count == 0) return [];
        Guid[] sprayed = [.. now.ByPlanting.Select(p => p.Key)], trees = [.. now.Trees.Keys];
        var growing = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.FinishedOn == null && sprayed.Contains(p.Id)).ToListAsync(ct))
            .Select(p => (Where: p.Bed is { } bed ? JobRules.In(bed.Name, areas.Of(bed)) : p.Plant.Name, Its: now.ByPlanting[p.Id]));
        var bare = (await db.Beds.AsNoTracking().Where(b => trees.Contains(b.Id)).ToListAsync(ct)).Select(b => (Where: JobRules.In(b.Name, areas.Of(b)), Its: (IEnumerable<Sprayed>)now.Trees[b.Id].Its));
        // A chore for it says so itself.
        var since = GardenClock.At(clock.Today.AddDays(-367), TimeOnly.MinValue, clock.Zone);
        var grounds = (await db.SprayGrounds.AsNoTracking().Where(g => g.Spray.SprayedAt >= since && !db.Chores.Any(c => c.Kind == (short)Contracts.Garden.V1.ChoreKind.Spray && c.GroundId == g.GroundId))
            .Select(g => new { g.GroundId, g.Ground.Name, g.Ground.AreaId, g.SprayId, g.Spray.ProductId, Product = g.Spray.Product.Name, g.Spray.SprayedAt }).ToListAsync(ct))
            .GroupBy(g => g.GroundId).Select(g => (Where: JobRules.In(g.First().Name, areas.Of(g.First().AreaId)), Its: g.Select(s => new Sprayed(s.SprayId, s.ProductId, s.Product, s.SprayedAt, clock.DayOf(s.SprayedAt), null))));
        return [.. growing.Concat(bare).Concat(grounds).SelectMany(g => g.Its.Where(s => every.ContainsKey(s.ProductId)).GroupBy(s => s.ProductId).Select(s => (g.Where, Last: s.MaxBy(x => x.At)!)))
            .GroupBy(x => x.Last.SprayId).Select(g => (g.First().Last, Where: g.Select(x => x.Where).Distinct().Order(StringComparer.CurrentCulture).ToList()))
            .OrderBy(x => x.Last.At).Select(x => new SprayToRepeat(x.Last.SprayId, x.Last.Product, JobRules.List(x.Where), x.Last.On, Withholding.Clear(x.Last.On, every[x.Last.ProductId])))];
    }

    /// <summary>Where children and pets are to keep off now, by lawn, hedge or bed. For a lawn or a hedge, when nobody has typed what its label says, it says to look.</summary>
    internal async Task<IReadOnlyDictionary<Guid, KeptOff>> KeepOffAsync(CancellationToken ct, Guid? spray = null)
    {
        var (now, since) = (clock.Now, clock.Now.AddHours(-KeepOff.MostHours));
        var grounds = await db.SprayGrounds.AsNoTracking().Where(g => g.Spray.SprayedAt > since && (spray == null || g.SprayId == spray))
            .Select(g => new { Id = g.GroundId, g.Ground.Name, Ask = true, g.Spray.SprayedAt, Then = g.Spray.KeepOffHours, Now = g.Spray.Product.KeepOffHours, Dry = g.Spray.KeepOffUntilDry || g.Spray.Product.KeepOffUntilDry }).ToListAsync(ct);
        var beds = await db.Sprays.AsNoTracking().Where(s => s.SprayedAt > since && (spray == null || s.Id == spray))
            .SelectMany(s => s.Beds.Select(b => new { Id = b.BedId, b.Bed.Name, Ask = false, s.SprayedAt, Then = s.KeepOffHours, Now = s.Product.KeepOffHours, Dry = s.KeepOffUntilDry || s.Product.KeepOffUntilDry })).ToListAsync(ct);
        // The longer of what the label said that day and says now.
        return grounds.Concat(beds).GroupBy(s => (s.Id, s.Name, s.Ask)).OrderBy(g => g.Key.Name, StringComparer.CurrentCulture)
            .Select(g => (g.Key.Id, g.Key.Name, Its: KeepOff.Of(g.Select(s => new SprayedThere(s.SprayedAt, s.Then > s.Now ? s.Then : s.Now ?? s.Then, s.Dry)), now, clock.Zone, g.Key.Ask)))
            .Where(g => g.Its is not null).ToDictionary(g => g.Id, g => new KeptOff(g.Name, g.Its!.ForAll(g.Name), g.Its));
    }

    /// <summary>
    /// Something recorded, moved or put right after a bed was sprayed that it was in that day: the spray covers it as well. Call it with the row of the bed it's in now held, as recording a spray holds it too, so one of the two always
    /// sees the other. One put in after a spray isn't covered, and neither is one that was in another bed.
    /// </summary>
    public async Task CoverAsync(PlantingEntity planting, CancellationToken ct)
    {
        var sprays = new HashSet<Guid>();
        foreach (var stay in Stays(planting, await db.PlantingMoves.AsNoTracking().Where(m => m.PlantingId == planting.Id).ToListAsync(ct)))
        {
            var (from, to) = (GardenClock.At(stay.From, TimeOnly.MinValue, clock.Zone), stay.To == DateOnly.MaxValue ? DateTimeOffset.MaxValue : GardenClock.At(stay.To.AddDays(1), TimeOnly.MinValue, clock.Zone));
            // Held, so none is removed before this is saved.
            sprays.UnionWith(await db.Sprays.Where(s => s.Beds.Any(b => b.BedId == stay.Bed) && s.SprayedAt >= from && s.SprayedAt < to).OrderBy(s => s.Id).ForKeyShare().Select(s => s.Id).ToListAsync(ct));
        }

        await db.InsertAllMissingAsync(sprays.Select(s => new SprayPlantingEntity { SprayId = s, PlantingId = planting.Id }), ct);
    }

    /// <summary>Whether it was in one of these beds that day, wherever it is now.</summary>
    /// <param name="planting">With its moves.</param>
    public bool WasIn(PlantingEntity planting, Guid[] beds, DateOnly day) => Stays(planting, planting.Moves).Any(s => beds.Contains(s.Bed) && s.From <= day && s.To >= day);

    private IReadOnlyList<Stay> Stays(PlantingEntity p, IEnumerable<PlantingMoveEntity> moves) => Whereabouts.Of(p.BedId, moves.OrderBy(m => m.MovedAt).ThenBy(m => m.Id).Select(m => new Moved(m.FromBedId, m.ArrivedOn, m.LeftOn)), p.StartedOn, p.FinishedOn);
}
