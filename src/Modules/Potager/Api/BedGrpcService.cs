using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class BedGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, Boxes boxes, INotifier notifier, Sprayings sprayings, IFeatures features, ISettings settings) : BedService.BedServiceBase
{
    public override async Task<ListBedsResponse> ListBeds(ListBedsRequest request, ServerCallContext context)
    {
        var beds = await db.Beds.AsNoTracking().OrderBy(b => b.NameKey).ToListAsync(context.CancellationToken);
        var growing = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && p.BedId != null).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(context.CancellationToken)).ToLookup(p => p.BedId!.Value);
        var now = await boxes.NowAsync(context.CancellationToken);
        var sprayed = await sprayings.NowAsync(context.CancellationToken);
        return new() { Beds = { beds.Select(b => ToContract(b, growing[b.Id], clock.Today, now.Areas, water: now.All.TryGetValue(b.Id, out var box) ? boxes.ToContract(box, now) : null, sprayed: sprayed)) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreateBedResponse> CreateBed(CreateBedRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Bed ?? new(), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var bed = new BedEntity { Id = Guid.CreateVersion7(), AddedOn = clock.Today };
        var problems = new Problems();
        Say(bed, said, problems);
        problems.Check(said.Placement is null || features.On(Switches.Map), "placement", Switches.Says(Switches.Map));
        var round = said.Shape == BedShape.Unspecified && said.Kind is BedKind.Pot or BedKind.Tree;
        bed.Place = MapPlaces.Read(problems, "", bed.Place with { Shape = (short)(round ? BedShape.Round : BedShape.Rectangle) }, said.Shape, said.WidthCm, said.LengthCm, said.Placement, said.Placement is null ? [] : await MapPlaces.AreasAsync(db, ct));
        problems.Throw();
        bed.UpdatedAt = Revisions.At(clock.Now);
        db.Beds.Add(bed);
        await db.SaveNamedAsync("Bed", bed.Name, ct);
        // Put on the map as it's made, it can be undone like any other change to it.
        if (bed.XCm is not null) await MapPlaces.RememberAsync(db, settings, bed, bed.UpdatedAt, bed.Place, await gardeners.WhoAsync(context.User(), ct), clock.Now, ct, added: true);
        await held.CommitAsync(ct);
        return new() { Bed = ToContract(bed, [], clock.Today, await AreaNames.ReadAsync(db, ct)) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CopyBedResponse> CopyBed(CopyBedRequest request, ServerCallContext context)
    {
        var (count, ct) = (request.Count == 0 ? 1 : request.Count, context.CancellationToken);
        if (count is < 1 or > Copies.Most) Problems.Throw("count", $"Between 1 and {Copies.Most}.");
        var first = Guid.CreateVersion7();
        if (request.FirstId.Length > 0 && (!Guid.TryParse(request.FirstId, out first) || first == Guid.Empty)) Problems.Throw("first_id", "That isn't an id.");
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var areas = await MapPlaces.AreasAsync(db, ct);
        // Held, so the same thing sent twice waits here and finds the first one's done.
        var bed = await MapPlaces.HeldAsync(db, Rpc.Id(request.Id, "Bed"), "", "", ct);
        if (await db.Beds.AnyAsync(b => b.Id == first, ct)) return new();
        var all = await db.Beds.AsNoTracking().ToListAsync(ct);
        IReadOnlyList<(int X, int Y)>? places = null;
        if (features.On(Switches.Map) && areas.FirstOrDefault(a => a.Id == bed.AreaId) is { } area && On(bed) is { } its)
        {
            places = Copies.Places(its, all.Where(b => b.AreaId == area.Id).Select(On).OfType<Rect>(), area.WidthCm, area.LengthCm, count, settings.Get(GardenSettings.CopyGap));
            if (places.Count < count) Problems.Throw("count", places.Count == 0 ? "There's no room in line with it. Move it first." : $"There's only room for {places.Count} more in line with it.");
        }

        var wicking = features.On(Switches.Wicking);
        var (now, who) = (Revisions.At(clock.Now), await gardeners.WhoAsync(context.User(), ct));
        BedEntity[] more = [.. Copies.Names(bed.Name, all.Select(b => b.NameKey).ToHashSet(), count).Select((name, i) => new BedEntity
        {
            Id = i == 0 ? first : Guid.CreateVersion7(), Name = name, NameKey = Problems.Tidy(name).Key, Kind = bed.Kind, Size = bed.Size, Sun = bed.Sun, ReservoirLitres = wicking ? bed.ReservoirLitres : null, HasFloat = wicking && bed.HasFloat, WaterEveryDays = bed.WaterEveryDays, FeedEveryWeeks = bed.FeedEveryWeeks,
            Place = bed.Place with { AreaId = places is null ? null : bed.AreaId, XCm = places?[i].X, YCm = places?[i].Y, TurnDeg = places is null ? null : bed.TurnDeg }, AddedOn = clock.Today, UpdatedAt = now,
        })];
        db.Beds.AddRange(more);
        await db.SaveNamedAsync("Bed", more[0].Name, ct);
        // A moment apart, so Undo takes the last of them first.
        if (places is not null) foreach (var (one, i) in more.Select((b, i) => (b, i))) await MapPlaces.RememberAsync(db, settings, one, now, one.Place, who, now.AddMicroseconds(i), ct, added: true, together: more.Length);
        await held.CommitAsync(ct);
        var names = await AreaNames.ReadAsync(db, ct);
        return new() { Beds = { more.Select(b => ToContract(b, [], clock.Today, names)) } };

        static Rect? On(BedEntity b) => b is { XCm: { } x, YCm: { } y, WidthCm: { } width, LengthCm: { } length } ? new Rect(x, y, width, length, b.TurnDeg ?? 0) : null;
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdateBedResponse> UpdateBed(UpdateBedRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Bed ?? new(), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var bed = await MapPlaces.HeldAsync(db, Rpc.Id(said.Id, "Bed"), said.Revision, Revisions.Changed, ct);
        var (was, before, box) = (bed.Place, bed.UpdatedAt, bed.ReservoirLitres is not null);
        var problems = new Problems();
        Say(bed, said, problems);
        bed.Place = MapPlaces.Read(problems, "", was, said.Shape, said.WidthCm, said.LengthCm, null, []);
        problems.Throw();
        var edited = db.ChangeTracker.HasChanges();
        bed.UpdatedAt = MapPlaces.After(before, clock.Now);
        await db.SaveNamedAsync("Bed", bed.Name, ct);
        // A new name doesn't stop the last move being undone.
        if (bed.Place == was) await MapPlaces.CarryAsync(db, bed, before, ct);
        if (edited) await MapPlaces.KeepAsync(db, bed, ct);
        await held.CommitAsync(ct);
        if (box && bed.ReservoirLitres is null) await WithdrawAsync();
        var growing = await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && p.BedId == bed.Id).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct);
        return new() { Bed = ToContract(bed, growing, clock.Today, await AreaNames.ReadAsync(db, ct), sprayed: await sprayings.NowAsync(ct)) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeleteBedResponse> DeleteBed(DeleteBedRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Bed");
        // Its row is held first: whatever is being planted in it has either finished, and is seen here, or waits and finds it gone.
        await using var held = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var bed = await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {id} FOR UPDATE").AsNoTracking().FirstOrDefaultAsync(context.CancellationToken) ?? throw Rpc.NotFound("Bed");
        if (await db.Plantings.AnyAsync(p => p.BedId == id && p.FinishedOn == null, context.CancellationToken)) Problems.Throw("id", "Something is still growing there. Finish it first.");
        await db.Beds.Where(b => b.Id == id).ExecuteDeleteAsync(context.CancellationToken);
        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        await held.CommitAsync(context.CancellationToken);
        if (bed.ReservoirLitres is not null) await WithdrawAsync();
        return new();
    }

    /// <summary>It may be named among the boxes to fill. The others are still in "Needs a look".</summary>
    private Task WithdrawAsync() => notifier.WithdrawAsync(PotagerModule.Id, Notifications.FillNotices.About, ct: CancellationToken.None);

    private void Say(BedEntity bed, Bed said, Problems problems)
    {
        (bed.Name, bed.NameKey) = problems.Name(said.Name, "Give it a name.");
        problems.Check(Enum.IsDefined(said.Kind), "kind", "Choose a bed, a raised bed, a pot or a tree.");
        problems.Check(Enum.IsDefined(said.Sun), "sun", "Choose full sun, part shade or shade.");
        bed.Kind = (short)(said.Kind == BedKind.Unspecified ? BedKind.Bed : said.Kind);
        bed.Sun = (short)said.Sun;
        bed.Size = problems.Text(said.Size, "size", 60);
        bed.Note = problems.Text(said.Note, "note", 500);
        bed.WaterEveryDays = problems.Number(said.WaterEveryDays, "water_every_days", 60);
        bed.FeedEveryWeeks = problems.Number(said.FeedEveryWeeks, "feed_every_weeks", 52);
        if (!features.On(Switches.Wicking))
        {
            // What it holds is kept for when it's on again, and nothing new is taken.
            problems.Check(said.ReservoirLitres == 0 || said.ReservoirLitres == bed.ReservoirLitres, "reservoir_litres", Switches.Says(Switches.Wicking));
            problems.Check(!said.HasFloat || bed.HasFloat, "has_float", Switches.Says(Switches.Wicking));
            return;
        }

        problems.Check(said.ReservoirLitres is 0 or (>= 5 and <= 2000), "reservoir_litres", "Between 5 and 2,000 litres, or leave it empty.");
        problems.Check(said.ReservoirLitres == 0 || said.Kind != BedKind.Tree, "reservoir_litres", "A tree doesn't hold water underneath.");
        bed.ReservoirLitres = said.ReservoirLitres is >= 5 and <= 2000 ? (short)said.ReservoirLitres : null;
        problems.Check(!said.HasFloat || said.ReservoirLitres != 0, "has_float", "Only a box that holds water underneath has a float.");
        bed.HasFloat = said.HasFloat && bed.ReservoirLitres is not null;
    }

    // Without what was sprayed nothing is said to be ready: that isn't known, or it's of a day gone by.
    internal static Bed ToContract(BedEntity b, IEnumerable<PlantingEntity> growing, DateOnly today, AreaNames areas, IEnumerable<Mark>? marks = null, Water? water = null, Func<PlantingEntity, bool>? needs = null, SpraysNow? sprayed = null) => new()
    {
        Id = b.Id.ToString(), Name = b.Name, Kind = (BedKind)b.Kind, Size = b.Size, Sun = (Sun)b.Sun, Note = b.Note, WaterEveryDays = b.WaterEveryDays ?? 0, FeedEveryWeeks = b.FeedEveryWeeks ?? 0, ReservoirLitres = b.ReservoirLitres ?? 0, HasFloat = b.HasFloat, Water = water,
        Shape = (BedShape)b.Shape, WidthCm = b.WidthCm ?? 0, LengthCm = b.LengthCm ?? 0, Placement = b is { AreaId: { } area, XCm: { } x, YCm: { } y, TurnDeg: { } turn } ? new() { AreaId = area.ToString(), XCm = x, YCm = y, TurnDeg = turn } : null, AreaName = areas.Of(b),
        Revision = Revisions.Of(b.UpdatedAt), Marks = { marks ?? [] }, NoPicking = sprayed?.SaysTree(b.Id) ?? "",
        Growing = { growing.Select(p => new Growing { NoPicking = sprayed?.Says(p) ?? "", NeedsSupport = needs?.Invoke(p) == true, PlantingId = p.Id.ToString(), PlantName = p.Plant.Name, ReadyOn = p.ReadyOn.Day(), Ready = sprayed is not null && sprayed.Of(p) is null && PlantingRules.IsReady(p.ReadyOn, p.FinishedOn, today), Variety = p.Variety, Patch = p.Plot is { } plot ? BedPlots.ToContract(plot) : null, Count = p.Count ?? 0, FamilyName = Rotation.Name((Family)p.Plant.Family) }) },
    };
}
