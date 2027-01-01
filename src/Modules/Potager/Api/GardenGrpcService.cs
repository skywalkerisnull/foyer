using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>The garden's map (docs/adr/0016).</summary>
[Authorize(Policy = Policies.Member)]
public sealed class GardenGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, Boxes boxes, GardenConditions conditions, Frosts frosts, Supports supports, Sprayings sprayings, ISettings settings) : GardenService.GardenServiceBase
{
    private const string Moved = "Someone moved this while you had it open.";

    public override async Task<GetGardenResponse> GetGarden(GetGardenRequest request, ServerCallContext context)
    {
        var (today, now, ct) = (clock.Today, clock.Now, context.CancellationToken);
        var problems = new Problems();
        var on = problems.Past(request.On, today) is { } asked && asked < today ? asked : (DateOnly?)null;
        problems.Throw();
        var beds = await db.Beds.AsNoTracking().OrderBy(b => b.NameKey).ToListAsync(ct);
        var plantings = db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.BedId != null);
        var growing = (await (on is { } day ? plantings.InOn(day) : plantings.Where(p => p.FinishedOn == null)).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.BedId!.Value);
        if (on is { } then)
        {
            var those = await AreaNames.ReadAsync(db, ct);
            var was = new GetGardenResponse { On = then.Day(), Areas = { those.All.Select(ToContract) }, Beds = { beds.Select(b => BedGrpcService.ToContract(b, growing[b.Id], then, those)) } };
            AddSupports(was, await supports.NowAsync(ct, then), supports.Which(request.Shade), then);
            return was;
        }

        var wicking = await boxes.NowAsync(ct);
        var due = await DueAsync(wicking, ct);
        var cold = (await frosts.TonightAsync(ct))?.Frost.Beds ?? [];
        var areas = wicking.Areas;
        var sprayed = await sprayings.NowAsync(ct);
        var response = new GetGardenResponse { Areas = { areas.All.Select(ToContract) }, Beds = { beds.Select(b => BedGrpcService.ToContract(b, growing[b.Id], today, areas, Marks(due, cold, b.Id, growing[b.Id], sprayed), Water(wicking, b.Id), supports.Needs, sprayed)) } };
        if (wicking.Weather is { } home)
        {
            (response.WeatherLine, response.WeatherStale, response.Credit, response.CreditUrl) = (WeatherLine.Of(home, now, today), home.Oldest is { } at && now - at >= HomeWeather.Stale, home.Credit, home.CreditUrl);
            response.WeatherAsOf = home.Oldest?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }

        AddSupports(response, await supports.NowAsync(ct, home: wicking.Weather), supports.Which(request.Shade), today);
        if (await supports.WindAsync(ct) is { Length: > 0 } wind) response.Notes.Add(wind);
        if (await gardeners.WhoAsync(context.User(), ct) is { } who)
        {
            var since = now.AddDays(-settings.Get(GardenSettings.MapUndoFor));
            response.LastMove = await db.MapMoves.AsNoTracking().Where(m => m.MovedBy == who && m.MovedAt >= since && m.Bed!.UpdatedAt == m.MadeRevision).OrderByDescending(m => m.MovedAt).ThenByDescending(m => m.Id)
                .Select(m => new Move { Id = m.Id.ToString(), BedId = m.BedId.ToString(), BedName = m.Bed!.Name }).FirstOrDefaultAsync(ct);
        }

        return response;
    }

    private static void AddSupports(GetGardenResponse response, SupportsNow now, ShadeDay shade, DateOnly day)
    {
        response.Shade = now.Latitude is null ? ShadeDay.Unspecified : shade;
        response.Supports.AddRange(now.All.Select(s => SupportGrpcService.ToContract(s, now)));
        if (shade == ShadeDay.Off || now.Latitude is not { } latitude) return;
        var of = shade == ShadeDay.Midwinter ? Shade.Midwinter(latitude, day.Year) : day;
        static int Whole(double cm) => (int)Math.Round(cm, MidpointRounding.AwayFromZero);
        response.Shadows.AddRange(from s in now.All
                                  let shadow = now.ShadowOf(s, of, shade == ShadeDay.Midwinter ? null : day)
                                  where shadow is not null
                                  select new SupportShadow { SupportId = s.Id.ToString(), AcrossCm = Whole(shadow.Value.AcrossCm), DownCm = Whole(shadow.Value.DownCm), LengthCm = Whole(shadow.Value.Length) });
    }

    /// <summary>What the map marks is what Jobs says: something picked yesterday isn't marked again today.</summary>
    private async Task<HashSet<JobKey>> DueAsync(BoxesNow wicking, CancellationToken ct) => [.. (await TodaysJobs.DueAsync(db, wicking, conditions, clock, sprayings, ct)).Where(j => j.Pressing || j.Key.Sort is JobSort.Water or JobSort.Fill).Select(j => j.Key)];

    private Water? Water(BoxesNow wicking, Guid bed) => wicking.All.TryGetValue(bed, out var box) ? boxes.ToContract(box, wicking) : null;

    private static IEnumerable<Mark> Marks(HashSet<JobKey> due, IReadOnlyCollection<Guid> cold, Guid bed, IEnumerable<PlantingEntity> growing, SpraysNow sprayed)
    {
        if (due.Contains(new(JobSort.Water, bed))) yield return Mark.NeedsWater;
        if (due.Contains(new(JobSort.Fill, bed))) yield return Mark.NeedsFilling;
        if (growing.Any(p => due.Contains(new(JobSort.Harvest, p.Id)) && sprayed.Of(p) is null)) yield return Mark.Ready;
        if (cold.Contains(bed)) yield return Mark.Frost;
        if (growing.Any(p => sprayed.Of(p) is not null) || sprayed.SaysTree(bed).Length > 0) yield return Mark.NoPicking;
    }

    public override async Task<GetBedResponse> GetBed(GetBedRequest request, ServerCallContext context)
    {
        var (id, today, ct) = (Rpc.Id(request.Id, "Bed"), clock.Today, context.CancellationToken);
        var bed = await db.Beds.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw Rpc.NotFound("Bed");
        var all = await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.BedId == id).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct);
        PlantingEntity[] growing = [.. all.Where(p => p.FinishedOn is null)];
        var wicking = await boxes.NowAsync(ct);
        var areas = wicking.Areas;
        var sprayed = await sprayings.NowAsync(ct);
        return new()
        {
            Bed = BedGrpcService.ToContract(bed, growing, today, areas, Marks(await DueAsync(wicking, ct), (await frosts.TonightAsync(ct))?.Frost.Beds ?? [], id, growing, sprayed), Water(wicking, id), supports.Needs, sprayed),
            Free = { bed.Kind == (short)BedKind.Tree ? [] : BedPlots.Free(bed, growing, areas) },
            Before = { all.Where(p => p.FinishedOn is not null).OrderByDescending(p => p.FinishedOn).ThenByDescending(p => p.StartedOn).Select(p => PlantingGrpcService.ToContract(p, today, areas)) },
            Families = { !Rotation.In((BedKind)bed.Kind) ? [] : Rotation.Waiting(today, BedPlots.Grown(all), conditions.Rest).Select(g => new FamilyHere { Family = g.Family, FamilyName = Rotation.Name(g.Family), PlantName = g.Plant, LastOn = g.To.Day(), ClearOn = Rotation.Clear(g, conditions.Rest).Day() }) },
        };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    [NeedsFeature(Switches.Map)]
    public override async Task<CreateAreaResponse> CreateArea(CreateAreaRequest request, ServerCallContext context)
    {
        var area = new AreaEntity { Id = Guid.CreateVersion7(), AddedAt = clock.Now };
        Say(area, request.Area ?? new());
        db.Areas.Add(area);
        await db.SaveNamedAsync("Area", area.Name, context.CancellationToken);
        return new() { Area = ToContract(area) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    [NeedsFeature(Switches.Map)]
    public override async Task<UpdateAreaResponse> UpdateArea(UpdateAreaRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Area ?? new(), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var area = await HeldAreaAsync(said.Id, ct);
        if (said.Revision.Length > 0 && said.Revision != Revisions.Of(area.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        Say(area, said);
        if (await db.Beds.Where(b => b.AreaId == area.Id && (b.XCm > said.WidthCm || b.YCm > said.LengthCm)).OrderBy(b => b.NameKey).Select(b => new { b.Name, Across = b.XCm > said.WidthCm }).FirstOrDefaultAsync(ct) is { } outside)
            Problems.Throw(outside.Across ? "width_cm" : "length_cm", $"{outside.Name} would be outside it. Move that first.");
        if (await db.Supports.AsNoTracking().Where(s => s.AreaId == area.Id && (s.X1Cm > said.WidthCm || s.X2Cm > said.WidthCm || s.Y1Cm > said.LengthCm || s.Y2Cm > said.LengthCm)).OrderBy(s => s.AddedAt).FirstOrDefaultAsync(ct) is { } past)
            Problems.Throw(past.X1Cm > said.WidthCm || past.X2Cm > said.WidthCm ? "width_cm" : "length_cm", $"{SupportText.The(past, new([area]), start: true)} would be outside it. Move that first.");
        if (await db.Grounds.AsNoTracking().Where(g => g.AreaId == area.Id && (g.X1Cm > said.WidthCm || g.X2Cm > said.WidthCm || g.Y1Cm > said.LengthCm || g.Y2Cm > said.LengthCm)).OrderBy(g => g.NameKey).FirstOrDefaultAsync(ct) is { } ground)
            Problems.Throw(ground.X1Cm > said.WidthCm || ground.X2Cm > said.WidthCm ? "width_cm" : "length_cm", $"{ground.Name} would be outside it. Move that first.");
        await db.SaveNamedAsync("Area", area.Name, ct);
        await held.CommitAsync(ct);
        return new() { Area = ToContract(area) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    [NeedsFeature(Switches.Map)]
    public override async Task<DeleteAreaResponse> DeleteArea(DeleteAreaRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        // Held first: whatever is being put on it is either there by now, or waits and finds it gone.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var area = await HeldAreaAsync(request.Id, ct);
        if (await db.Beds.CountAsync(b => b.AreaId == area.Id, ct) is > 0 and var there) Problems.Throw("id", $"There {(there == 1 ? "is a bed" : $"are {there} beds")} on its map. Move {(there == 1 ? "it" : "them")} to another area, or take {(there == 1 ? "it" : "them")} off the map, first.");
        if (await db.Supports.AnyAsync(s => s.AreaId == area.Id, ct)) Problems.Throw("id", "There's something to climb standing in it. Move or remove that first.");
        if (await db.Grounds.Where(g => g.AreaId == area.Id).Select(g => g.Name).FirstOrDefaultAsync(ct) is { } ground) Problems.Throw("id", $"{ground} is on its map. Move or remove that first.");
        db.Areas.Remove(area);
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        return new();
    }

    private async Task<AreaEntity> HeldAreaAsync(string said, CancellationToken ct) =>
        Rpc.Id(said, "Area") is var id && await db.Areas.Where(a => a.Id == id).ForUpdate().FirstOrDefaultAsync(ct) is { } area ? area : throw Rpc.NotFound("Area");

    private void Say(AreaEntity area, Area said)
    {
        var problems = new Problems();
        (area.Name, area.NameKey) = problems.Name(said.Name, "Give it a name.");
        foreach (var (cm, field) in ((int, string)[])[(said.WidthCm, "width_cm"), (said.LengthCm, "length_cm")]) problems.Check(cm is >= MapGeometry.LeastGarden and <= MapGeometry.MostGarden, field, "Between 1 and 200 metres.");
        problems.Check(said.NorthDeg is >= 0 and < 360, "north_deg", "Between 0 and 359 degrees.");
        problems.Throw();
        (area.WidthCm, area.LengthCm, area.NorthDeg, area.UpdatedAt) = (said.WidthCm, said.LengthCm, (short)said.NorthDeg, MapPlaces.After(area.UpdatedAt, clock.Now));
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    [NeedsFeature(Switches.Map)]
    public override async Task<PlaceBedResponse> PlaceBed(PlaceBedRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Bed"), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        IReadOnlyList<AreaEntity> areas = request.Placement is null ? [] : await MapPlaces.AreasAsync(db, ct);
        var bed = await MapPlaces.HeldAsync(db, id, request.Revision, Moved, ct);
        var problems = new Problems();
        var place = MapPlaces.Read(problems, "", bed.Place, request.Shape, request.WidthCm, request.LengthCm, request.Placement, areas);
        problems.Throw();
        if (request.Placement is null) place = place with { AreaId = null, XCm = null, YCm = null, TurnDeg = null };
        var move = "";
        if (place != bed.Place)
        {
            var (was, before) = (bed.Place, bed.UpdatedAt);
            (bed.Place, bed.UpdatedAt) = (place, MapPlaces.After(before, clock.Now));
            move = await MapPlaces.RememberAsync(db, settings, bed, before, was, await gardeners.WhoAsync(context.User(), ct), clock.Now, ct);
            await db.SaveChangesAsync(ct);
            await held.CommitAsync(ct);
        }

        return new() { Bed = await ReadAsync(bed, ct), MoveId = move };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    [NeedsFeature(Switches.Map)]
    public override async Task<UndoMoveResponse> UndoMove(UndoMoveRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Move"), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var who = await gardeners.WhoAsync(context.User(), ct);
        // Held first, as every change to the map does.
        var areas = await MapPlaces.AreasAsync(db, ct);
        // Then its bed, and only then this: whoever removes a bed takes them in that order too. Pressed twice, the second waits for the first and finds it done.
        var mine = db.MapMoves.AsNoTracking().Where(m => m.Id == id && m.MovedBy == who);
        if (await mine.Select(m => (Guid?)m.BedId).FirstOrDefaultAsync(ct) is not { } its || await db.Beds.Where(b => b.Id == its).ForUpdate().FirstOrDefaultAsync(ct) is not { } bed
            || await mine.FirstOrDefaultAsync(ct) is not { } move) return new();
        await db.MapMoves.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        var why = bed.UpdatedAt != move.MadeRevision || MapPlaces.IsKept(move) ? "It's been changed since, so that can't be undone."
            : !Fits(move.Before, areas) ? "Its area has been made smaller since, so that can't be undone."
            : move.Added && await db.Plantings.AnyAsync(p => p.BedId == bed.Id, ct) ? "Something has been planted there since, so it stays."
            : move.Added && await db.Supports.AnyAsync(s => s.BedId == bed.Id, ct) ? "There's something to climb on it since, so it stays."
            : move.Added && await db.Fills.AnyAsync(f => f.BedId == bed.Id, ct) ? "Its water has been recorded since, so it stays." : "";
        if (why.Length > 0)
        {
            await held.CommitAsync(ct);
            Problems.Throw("id", why);
        }

        if (move.Added)
        {
            await db.Beds.Where(b => b.Id == bed.Id).ExecuteDeleteAsync(ct);
            await db.JobTicks.Where(t => t.About == bed.Id).ExecuteDeleteAsync(ct);
            await held.CommitAsync(ct);
            return new();
        }

        // Not its old revision again: its name may have changed since. The change before this one is told, so it can be undone next.
        (bed.Place, bed.UpdatedAt) = (move.Before, MapPlaces.After(bed.UpdatedAt, clock.Now));
        await db.SaveChangesAsync(ct);
        await MapPlaces.CarryAsync(db, bed, move.FromRevision, ct);
        await held.CommitAsync(ct);
        return new() { Bed = await ReadAsync(bed, ct) };
    }

    private static bool Fits(BedPlace place, IReadOnlyList<AreaEntity> areas) => place is not { AreaId: { } its, XCm: { } x, YCm: { } y } || (areas.FirstOrDefault(a => a.Id == its) is { } area && MapGeometry.Inside(x, y, area.WidthCm, area.LengthCm));

    private async Task<Bed> ReadAsync(BedEntity bed, CancellationToken ct) =>
        BedGrpcService.ToContract(bed, await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && p.BedId == bed.Id).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct), clock.Today, await AreaNames.ReadAsync(db, ct), sprayed: await sprayings.NowAsync(ct));

    private static Area ToContract(AreaEntity a) => new() { Id = a.Id.ToString(), Name = a.Name, WidthCm = a.WidthCm, LengthCm = a.LengthCm, NorthDeg = a.NorthDeg, Revision = Revisions.Of(a.UpdatedAt) };
}
