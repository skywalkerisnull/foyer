using System.Globalization;
using System.Security.Claims;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Notifications;
using Potager.Rules;

namespace Potager.Api;

/// <summary>
/// The garden when the household moves (Foyer's ADR-0027). The map stays with the old one, and so do the beds that do: what was growing in them ends. A bed that comes keeps its history and waits
/// off the map, and a wicking box learns its water again, as another yard has other sun. Harvests, seeds, sprays and notes are kept as they are.
/// </summary>
internal sealed class GardenMove(PotagerDbContext db, GardenClock clock, INotifier notifier) : IMovesHome
{
    public string Module => PotagerModule.Id;

    /// <summary>As it's kept: a decimal made from the number itself isn't quite the same one.</summary>
    private static readonly decimal Untaught = Math.Round((decimal)Reservoir.StartingFactor, 2);

    /// <summary>What's likely: what's in the ground stays there.</summary>
    public static MovingWay Guess(BedKind kind) => kind is BedKind.Bed or BedKind.Tree ? MovingWay.Stays : MovingWay.Unsaid;

    public async Task<IReadOnlyList<MovingThing>> ThingsAsync(HomeMove move, CancellationToken ct)
    {
        var said = await db.MovingAnswersAsync(move, ct);
        var beds = await db.Beds.AsNoTracking().OrderBy(b => b.NameKey).ToListAsync(ct);
        var growing = (await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null && p.BedId != null).Select(p => new { p.BedId, p.Plant.Name }).ToListAsync(ct)).ToLookup(p => p.BedId, p => p.Name);
        var areas = await db.Areas.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        return [.. beds.Select(b => new MovingThing(b.Id.ToString(), b.Name, string.Join(", ", growing[b.Id].Distinct().Order(StringComparer.OrdinalIgnoreCase)),
            b.AreaId is { } area ? areas.GetValueOrDefault(area, "Garden") : "Garden", said.GetValueOrDefault(b.Id), Guess((BedKind)b.Kind)))];
    }

    public async Task SayAsync(HomeMove move, IReadOnlyDictionary<string, MovingWay> said, CancellationToken ct) => await db.SayMovingAsync(move, said, await db.Beds.Select(b => b.Id).ToListAsync(ct), ct);

    private static bool Leaves(MovingThing thing) => thing.Way is MovingWay.Stays or MovingWay.Gone;

    public async Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct)
    {
        var all = await ThingsAsync(move, ct);
        List<MovingChange> changes = [];
        if (all.Where(Leaves).ToList() is { Count: > 0 } left)
            changes.Add(new(left.Count == 1 ? "1 bed that doesn’t come" : $"{left.Count} beds that don’t come", "In your garden", $"Kept under {move.From}", left.Exists(b => b.About.Length > 0) ? "What’s growing there ends that day." : ""));
        if (all.Count(t => !Leaves(t)) is > 0 and var coming)
            changes.Add(new(coming == 1 ? "1 bed that comes" : $"{coming} beds that come", "On the map", $"Off the map, until you place {(coming == 1 ? "it" : "them")}", "What’s growing goes on, and the history stays."));
        var ids = all.Where(t => !Leaves(t)).Select(t => Guid.Parse(t.Id)).ToList();
        if (await db.Beds.CountAsync(b => b.ReservoirLitres != null && ids.Contains(b.Id), ct) is > 0 and var boxes)
            changes.Add(new(boxes == 1 ? "1 wicking box" : $"{boxes} wicking boxes", "What you’ve taught it", "Learns again", "How fast one empties depends on the yard it’s in."));
        if (await db.Areas.AnyAsync(ct)) changes.Add(new("The map", "Your garden", $"Kept under {move.From}", "You draw the new one when you’re there."));
        if (await db.Grounds.CountAsync(ct) is > 0 and var grounds) changes.Add(new(grounds == 1 ? "1 lawn or hedge" : $"{grounds} lawns and hedges", "Looked after", $"Kept under {move.From}"));
        var chores = await db.Chores.AsNoTracking().Select(c => c.BedId).ToListAsync(ct);
        var goOn = chores.Count(b => b is { } bed && ids.Contains(bed));
        if (chores.Count - goOn is > 0 and var stop) changes.Add(new(stop == 1 ? "1 garden chore" : $"{stop} garden chores", "Going", stop == 1 ? "Stops" : "Stop", "For the lawns, the hedges and the garden as a whole."));
        if (goOn > 0) changes.Add(new($"{goOn} {(goOn == 1 ? "chore" : "chores")} on beds that come", "Going", "Carry on"));
        var months = await MonthsAsync(move, ct);
        var plants = await db.Plants.AsNoTracking().ToListAsync(ct);
        if (move.ToClimate == Climate.Unknown) changes.Add(new("Planting months", "As they are", "Not known yet", "They change once Foyer knows the climate there."));
        else if (plants.Count(p => To(move, p, months) is not null) is > 0 and var count)
            changes.Add(new($"Planting months of {count} {(count == 1 ? "plant" : "plants")}", "As they are", $"For {PlantMonths.Name(move.ToClimate)}", "Those you typed yourself stay as you have them."));
        else if (move.ToClimate != move.FromClimate && !months.North && months.Of.All(of => of.All(m => m.Climate != move.ToClimate))) changes.Add(new("Planting months", "As they are", "The same", $"We have none for {PlantMonths.Name(move.ToClimate)} yet, so go by what’s usual there."));
        return new(changes, ["Harvests, seeds and sprays", "Your plants and your notes"]);
    }

    private Task<PlantGrpcService.Known> MonthsAsync(HomeMove move, CancellationToken ct) => PlantGrpcService.MonthsAsync(db, move.ToClimate, move.ToNorth, ct);

    /// <summary>What its months change to. Those somebody typed stay, and so do all of them when it's the same climate: they had their say about that where they were.</summary>
    private static MonthsFor? To(HomeMove move, PlantEntity plant, PlantGrpcService.Known months) => move.ToClimate != Climate.Unknown && move.ToClimate != move.FromClimate && PlantGrpcService.Changes(plant, months) is { Own: false } to ? to.Months : null;

    public async Task SwitchAsync(HomeMove move, CancellationToken ct)
    {
        List<Guid> ended = [], stopped = [];
        await db.ChangeOverAsync(move, async () =>
        {
            var (id, at) = (move.Id, move.SwitchedAt!.Value);
            var day = clock.DayOf(at);
            // In the order every change to the map goes: the areas, then the beds. One drawn since is the new garden's.
            var areas = await db.Areas.Where(a => a.AddedAt <= at).OrderBy(a => a.Id).ForUpdate().ToListAsync(ct);
            var beds = await db.Beds.OrderBy(b => b.Id).ForUpdate().ToListAsync(ct);
            var left = (await ThingsAsync(move, ct)).Where(Leaves).Select(t => Guid.Parse(t.Id)).ToHashSet();
            var old = areas.Select(a => a.Id).ToHashSet();
            foreach (var bed in beds.Where(b => b.AddedOn <= day))
            {
                if (left.Contains(bed.Id))
                {
                    bed.LeftWith = id;
                    continue;
                }

                if (bed.AreaId is null && bed.ReservoirLitres is null || bed.AreaId is { } its && !old.Contains(its)) continue;
                var was = new BedBeforeMoveEntity { MoveId = id, BedId = bed.Id, AreaId = bed.AreaId, XCm = bed.XCm, YCm = bed.YCm, TurnDeg = bed.TurnDeg, WaterFactor = bed.WaterFactor };
                (bed.AreaId, bed.XCm, bed.YCm, bed.TurnDeg) = (null, null, null, null);
                if (bed.ReservoirLitres is not null) bed.WaterFactor = Untaught;
                was.MadeRevision = bed.UpdatedAt = MapPlaces.After(bed.UpdatedAt, clock.Now);
                db.BedsBeforeMove.Add(was);
            }

            var supports = await db.Supports.Where(s => s.AddedAt <= at && (s.AreaId != null || left.Contains(s.BedId!.Value))).ToListAsync(ct);
            foreach (var support in supports) support.LeftWith = id;
            var gone = supports.Select(s => s.Id).ToHashSet();
            foreach (var planting in await db.Plantings.Where(p => left.Contains(p.BedId!.Value) || gone.Contains(p.SupportId!.Value)).OrderBy(p => p.Id).ForUpdate().ToListAsync(ct))
            {
                var was = new PlantingBeforeMoveEntity { MoveId = id, PlantingId = planting.Id, BedId = planting.BedId, SupportId = planting.SupportId };
                if (planting.SupportId is { } climbs && gone.Contains(climbs)) planting.SupportId = null;
                if (planting.BedId is { } bed && left.Contains(bed))
                {
                    planting.BedId = null;
                    if (planting.FinishedOn is null)
                    {
                        planting.FinishedOn = was.EndedOn = planting.StartedOn > day ? planting.StartedOn : day;
                        ended.Add(planting.Id);
                    }
                }

                planting.UpdatedAt = MapPlaces.After(planting.UpdatedAt, clock.Now);
                db.PlantingsBeforeMove.Add(was);
            }

            foreach (var area in areas) area.LeftWith = id;
            // The lawns and hedges stay, and so does all that's done to them or to the garden as a whole. A chore for a bed goes where the bed does.
            var grounds = await db.Grounds.Where(g => g.AddedAt <= at).OrderBy(g => g.Id).ForUpdate().ToListAsync(ct);
            foreach (var ground in grounds) ground.LeftWith = id;
            Guid[] lawns = [.. grounds.Select(g => g.Id)], stay = [.. beds.Where(b => b.LeftWith == id).Select(b => b.Id)], drawn = [.. old];
            foreach (var chore in await db.Chores.Where(c => c.StartedOn <= day).OrderBy(c => c.Id).ForUpdate().ToListAsync(ct))
            {
                if (!(chore.BedId is { } on ? stay.Contains(on) : chore.GroundId is { } lawn ? lawns.Contains(lawn) : chore.AreaId is not { } part || drawn.Contains(part))) continue;
                chore.LeftWith = id;
                stopped.Add(chore.Id);
            }

            await db.ChoreRecords.Where(r => r.RecordedAt <= at && (r.BedId != null ? stay.Contains(r.BedId.Value) : r.GroundId != null ? lawns.Contains(r.GroundId.Value) : r.AreaId == null || drawn.Contains(r.AreaId.Value)))
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.LeftWith, id), ct);
            var months = await MonthsAsync(move, ct);
            foreach (var plant in await db.Plants.OrderBy(p => p.Id).ForUpdate().ToListAsync(ct))
            {
                if (To(move, plant, months) is not { } to) continue;
                var was = new MonthsBeforeMoveEntity { MoveId = id, PlantId = plant.Id, SowFrom = plant.SowFrom, SowTo = plant.SowTo, MonthsFor = plant.MonthsFor, Source = plant.Source, Note = plant.Note };
                PlantGrpcService.Use(plant, to, months, clock.Now);
                was.MadeRevision = plant.UpdatedAt;
                db.MonthsBeforeMove.Add(was);
            }

            await db.SaveChangesAsync(ct);
        }, ct);
        // A box that was low may be in the other garden now, or off the map. Those that are still low say so again.
        await notifier.WithdrawAsync(PotagerModule.Id, FillNotices.About, ct: CancellationToken.None);
        foreach (var planting in ended) await notifier.WithdrawAsync(PotagerModule.Id, ReadyNotices.About(planting.ToString()), ct: CancellationToken.None);
        foreach (var chore in stopped) await notifier.WithdrawAsync(PotagerModule.Id, Chores.AboutOf(chore), ct: CancellationToken.None);
    }

    public Task TakeBackAsync(HomeMove move, CancellationToken ct) => db.PutBackAsync(move, async () =>
    {
        var id = move.Id;
        foreach (var area in await db.Areas.IgnoreQueryFilters([PotagerDbContext.Here]).Where(a => a.LeftWith == id).OrderBy(a => a.Id).ForUpdate().ToListAsync(ct))
        {
            (area.Name, area.NameKey) = Problems.Tidy(await MovingParts.NameAgainAsync(area.Name, move.From, 60, name =>
            {
                var key = Problems.Tidy(name).Key;
                return db.Areas.AnyAsync(a => a.NameKey == key, ct);
            }));
            area.LeftWith = null;
            await db.SaveChangesAsync(ct);
        }

        foreach (var bed in await db.Beds.IgnoreQueryFilters([PotagerDbContext.Here]).Where(b => b.LeftWith == id).OrderBy(b => b.Id).ForUpdate().ToListAsync(ct))
        {
            (bed.Name, bed.NameKey) = Problems.Tidy(await MovingParts.NameAgainAsync(bed.Name, move.From, 60, name =>
            {
                var key = Problems.Tidy(name).Key;
                return db.Beds.AnyAsync(b => b.NameKey == key, ct);
            }));
            bed.LeftWith = null;
            await db.SaveChangesAsync(ct);
        }

        foreach (var ground in await db.Grounds.IgnoreQueryFilters([PotagerDbContext.Here]).Where(g => g.LeftWith == id).OrderBy(g => g.Id).ForUpdate().ToListAsync(ct))
        {
            (ground.Name, ground.NameKey) = Problems.Tidy(await MovingParts.NameAgainAsync(ground.Name, move.From, 60, name =>
            {
                var key = Problems.Tidy(name).Key;
                return db.Grounds.AnyAsync(g => g.NameKey == key, ct);
            }));
            ground.LeftWith = null;
            await db.SaveChangesAsync(ct);
        }

        await db.Chores.IgnoreQueryFilters([PotagerDbContext.Here]).Where(c => c.LeftWith == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.LeftWith, (Guid?)null), ct);
        await db.ChoreRecords.IgnoreQueryFilters([PotagerDbContext.Here]).Where(r => r.LeftWith == id).ExecuteUpdateAsync(r => r.SetProperty(x => x.LeftWith, (Guid?)null), ct);
        await db.Supports.IgnoreQueryFilters([PotagerDbContext.Here]).Where(s => s.LeftWith == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeftWith, (Guid?)null), ct);
        var beds = await db.BedsBeforeMove.Where(b => b.MoveId == id).ToDictionaryAsync(b => b.BedId, ct);
        foreach (var bed in await db.Beds.Where(b => beds.Keys.Contains(b.Id)).OrderBy(b => b.Id).ForUpdate().ToListAsync(ct))
        {
            var was = beds[bed.Id];
            // One they've changed since stays as they have it, but it can't be where it was and nowhere.
            if (bed.AreaId is null && (was.AreaId is null || bed.WidthCm is not null)) (bed.AreaId, bed.XCm, bed.YCm, bed.TurnDeg) = (was.AreaId, was.XCm, was.YCm, was.TurnDeg);
            if (bed.WaterFactor == Untaught) bed.WaterFactor = was.WaterFactor;
            bed.UpdatedAt = MapPlaces.After(bed.UpdatedAt, clock.Now);
        }

        var plantings = await db.PlantingsBeforeMove.Where(p => p.MoveId == id).ToDictionaryAsync(p => p.PlantingId, ct);
        foreach (var planting in await db.Plantings.Where(p => plantings.Keys.Contains(p.Id)).OrderBy(p => p.Id).ForUpdate().ToListAsync(ct))
        {
            var was = plantings[planting.Id];
            planting.BedId ??= was.BedId;
            planting.SupportId ??= was.SupportId;
            if (was.EndedOn is { } ended && planting.FinishedOn == ended) planting.FinishedOn = null;
            planting.UpdatedAt = MapPlaces.After(planting.UpdatedAt, clock.Now);
        }

        var months = await db.MonthsBeforeMove.Where(p => p.MoveId == id).ToDictionaryAsync(p => p.PlantId, ct);
        foreach (var plant in await db.Plants.Where(p => months.Keys.Contains(p.Id)).OrderBy(p => p.Id).ForUpdate().ToListAsync(ct))
        {
            var was = months[plant.Id];
            if (plant.UpdatedAt != was.MadeRevision) continue;
            (plant.SowFrom, plant.SowTo, plant.MonthsFor, plant.Source, plant.Note, plant.UpdatedAt) = (was.SowFrom, was.SowTo, was.MonthsFor, was.Source, was.Note, MapPlaces.After(plant.UpdatedAt, clock.Now));
        }

        db.RemoveRange(beds.Values);
        db.RemoveRange(plantings.Values);
        db.RemoveRange(months.Values);
    }, ct);

    public Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct) => db.HasMovedAsync(move, ct);

    public async Task<IReadOnlyList<MovingNeed>> NeedsAsync(HomeMove move, CancellationToken ct)
    {
        List<MovingNeed> needs = [];
        if (await db.BedsBeforeMove.AnyAsync(b => b.MoveId == move.Id && b.AreaId != null, ct) || await db.Areas.IgnoreQueryFilters([PotagerDbContext.Here]).AnyAsync(a => a.LeftWith == move.Id, ct))
            needs.Add(new("Draw the new garden", "Then put your beds and pots on it", "/potager/garden/setup", await db.Areas.AnyAsync(ct)));
        // It came too late for the day itself, or nobody had asked what the climate is there.
        var months = await MonthsAsync(move, ct);
        if ((await db.Plants.AsNoTracking().ToListAsync(ct)).Exists(p => To(move, p, months) is not null))
            needs.Add(new("Planting months", $"Yours aren’t for {PlantMonths.Name(move.ToClimate)} yet", "/potager/plants/months"));
        return needs;
    }

    public async Task<IReadOnlyList<LeftBehind>> LeftAsync(HomeMove move, ClaimsPrincipal user, CancellationToken ct)
    {
        var beds = await db.Beds.IgnoreQueryFilters([PotagerDbContext.Here]).AsNoTracking().Where(b => b.LeftWith == move.Id).OrderBy(b => b.NameKey).Select(b => new { b.Id, b.Name, b.Size }).ToListAsync(ct);
        var were = await db.PlantingsBeforeMove.AsNoTracking().Where(p => p.MoveId == move.Id && p.BedId != null).Join(db.Plantings, p => p.PlantingId, p => p.Id, (was, p) => new { was.BedId, p.Id, p.Plant.Name, p.StartedOn }).OrderByDescending(p => p.StartedOn).ThenBy(p => p.Name).ToListAsync(ct);
        var names = beds.ToDictionary(b => b.Id, b => b.Name);
        var lawns = await db.Grounds.IgnoreQueryFilters([PotagerDbContext.Here]).AsNoTracking().Where(g => g.LeftWith == move.Id).OrderBy(g => g.NameKey).Select(g => g.Name).ToListAsync(ct);
        var done = (await db.ChoreRecords.IgnoreQueryFilters([PotagerDbContext.Here]).AsNoTracking().Where(r => r.LeftWith == move.Id && !r.Skipped).Select(r => new { r.Title, r.DoneOn }).ToListAsync(ct))
            .GroupBy(r => r.Title).Select(r => (Title: r.Key, Times: r.Count(), Last: r.Max(x => x.DoneOn))).OrderByDescending(r => r.Last).ThenBy(r => r.Title, StringComparer.CurrentCulture);
        return
        [
            new("Beds and pots", [.. beds.Select(b => new LeftThing(b.Name, b.Size))]),
            new("Lawns and hedges", [.. lawns.Select(l => new LeftThing(l, ""))]),
            new("Chores done there", [.. done.Select(d => new LeftThing(d.Title, $"{(d.Times == 1 ? "Once" : $"{d.Times} times")}, last on {d.Last.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}"))]),
            new("What you grew there", [.. were.Where(p => names.ContainsKey(p.BedId!.Value)).Select(p => new LeftThing(p.Name, $"{names[p.BedId!.Value]} · {p.StartedOn.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}", $"/potager/plantings/{p.Id}"))]),
        ];
    }
}
