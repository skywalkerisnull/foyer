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
public sealed class GardenGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, Boxes boxes) : GardenService.GardenServiceBase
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
        var garden = await db.Garden.AsNoTracking().FirstOrDefaultAsync(ct) is { } said ? ToContract(said) : null;
        if (on is { } then) return new() { On = then.Day(), Garden = garden, Beds = { beds.Select(b => BedGrpcService.ToContract(b, growing[b.Id], then)) } };
        var wicking = await boxes.NowAsync(ct);
        var due = await DueAsync(wicking, ct);
        var response = new GetGardenResponse { Garden = garden, Beds = { beds.Select(b => BedGrpcService.ToContract(b, growing[b.Id], today, Marks(due, b.Id, growing[b.Id]), Water(wicking, b.Id))) } };
        if (wicking.Weather is { } home)
        {
            (response.WeatherLine, response.WeatherStale, response.Credit, response.CreditUrl) = (WeatherLine.Of(home, now, today), home.FetchedAt is { } at && now - at >= HomeWeather.Stale, home.Credit, home.CreditUrl);
            response.WeatherAsOf = home.FetchedAt?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }

        if (await gardeners.WhoAsync(context.User(), ct) is { } who)
        {
            var since = now - MapPlaces.Undoable;
            response.LastMove = await db.MapMoves.AsNoTracking().Where(m => m.MovedBy == who && m.MovedAt >= since && m.Bed!.UpdatedAt == m.MadeRevision).OrderByDescending(m => m.MovedAt).ThenByDescending(m => m.Id)
                .Select(m => new Move { Id = m.Id.ToString(), BedId = m.BedId.ToString(), BedName = m.Bed!.Name }).FirstOrDefaultAsync(ct);
        }

        return response;
    }

    /// <summary>What the map marks is what Jobs says: something picked yesterday isn't marked again today.</summary>
    private async Task<HashSet<JobKey>> DueAsync(BoxesNow wicking, CancellationToken ct) => [.. (await TodaysJobs.DueAsync(db, wicking, clock.Today, ct)).Where(j => j.Pressing || j.Key.Sort is JobSort.Water or JobSort.Fill).Select(j => j.Key)];

    private Water? Water(BoxesNow wicking, Guid bed) => wicking.All.TryGetValue(bed, out var box) ? boxes.ToContract(box, wicking.Weather) : null;

    private static IEnumerable<Mark> Marks(HashSet<JobKey> due, Guid bed, IEnumerable<PlantingEntity> growing)
    {
        if (due.Contains(new(JobSort.Water, bed))) yield return Mark.NeedsWater;
        if (due.Contains(new(JobSort.Fill, bed))) yield return Mark.NeedsFilling;
        if (growing.Any(p => due.Contains(new(JobSort.Harvest, p.Id)))) yield return Mark.Ready;
    }

    public override async Task<GetBedResponse> GetBed(GetBedRequest request, ServerCallContext context)
    {
        var (id, today, ct) = (Rpc.Id(request.Id, "Bed"), clock.Today, context.CancellationToken);
        var bed = await db.Beds.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw Rpc.NotFound("Bed");
        var all = await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.BedId == id).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct);
        PlantingEntity[] growing = [.. all.Where(p => p.FinishedOn is null)];
        var (garden, wicking) = (await db.Garden.AsNoTracking().FirstOrDefaultAsync(ct), await boxes.NowAsync(ct));
        return new()
        {
            Bed = BedGrpcService.ToContract(bed, growing, today, Marks(await DueAsync(wicking, ct), id, growing), Water(wicking, id)),
            Free = { bed.Kind == (short)BedKind.Tree ? [] : BedPlots.Free(bed, growing, garden) },
            Before = { all.Where(p => p.FinishedOn is not null).OrderByDescending(p => p.FinishedOn).ThenByDescending(p => p.StartedOn).Select(p => PlantingGrpcService.ToContract(p, today, garden)) },
            Families = { !Rotation.In((BedKind)bed.Kind) ? [] : Rotation.Waiting(today, BedPlots.Grown(all)).Select(g => new FamilyHere { Family = g.Family, FamilyName = Rotation.Name(g.Family), PlantName = g.Plant, LastOn = g.To.Day(), ClearOn = Rotation.Clear(g).Day() }) },
        };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<SetGardenResponse> SetGarden(SetGardenRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Garden ?? new(), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var garden = await db.Garden.FromSql($"SELECT * FROM potager.garden FOR UPDATE").FirstOrDefaultAsync(ct);
        if (said.Revision != (garden is null ? "" : Revisions.Of(garden.UpdatedAt))) Problems.Throw("revision", Revisions.Changed);
        var problems = new Problems();
        foreach (var (cm, field) in ((int, string)[])[(said.WidthCm, "width_cm"), (said.LengthCm, "length_cm")]) problems.Check(cm is >= MapGeometry.LeastGarden and <= MapGeometry.MostGarden, field, "Between 1 and 200 metres.");
        problems.Check(said.NorthDeg is >= 0 and < 360, "north_deg", "Between 0 and 359 degrees.");
        problems.Throw();
        if (await db.Beds.Where(b => b.XCm > said.WidthCm || b.YCm > said.LengthCm).OrderBy(b => b.NameKey).Select(b => new { b.Name, Across = b.XCm > said.WidthCm }).FirstOrDefaultAsync(ct) is { } outside)
            Problems.Throw(outside.Across ? "width_cm" : "length_cm", $"{outside.Name} would be outside it. Move that first.");
        if (garden is null) db.Garden.Add(garden = new());
        (garden.WidthCm, garden.LengthCm, garden.NorthDeg, garden.UpdatedAt) = (said.WidthCm, said.LengthCm, (short)said.NorthDeg, MapPlaces.After(garden.UpdatedAt, clock.Now));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two people said how big it is for the first time at once.
            Problems.Throw("revision", Revisions.Changed);
        }

        await held.CommitAsync(ct);
        return new() { Garden = ToContract(garden) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<PlaceBedResponse> PlaceBed(PlaceBedRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Bed"), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var garden = request.Placement is null ? null : await MapPlaces.GardenAsync(db, ct);
        var bed = await MapPlaces.HeldAsync(db, id, request.Revision, Moved, ct);
        var problems = new Problems();
        var place = MapPlaces.Read(problems, "", bed.Place, request.Shape, request.WidthCm, request.LengthCm, request.Placement, garden);
        problems.Throw();
        if (request.Placement is null) place = place with { XCm = null, YCm = null, TurnDeg = null };
        var move = "";
        if (place != bed.Place)
        {
            var (was, before) = (bed.Place, bed.UpdatedAt);
            (bed.Place, bed.UpdatedAt) = (place, MapPlaces.After(before, clock.Now));
            move = await MapPlaces.RememberAsync(db, bed, before, was, await gardeners.WhoAsync(context.User(), ct), clock.Now, ct);
            await db.SaveChangesAsync(ct);
            await held.CommitAsync(ct);
        }

        return new() { Bed = await ReadAsync(bed, ct), MoveId = move };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UndoMoveResponse> UndoMove(UndoMoveRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Move"), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var who = await gardeners.WhoAsync(context.User(), ct);
        // Held first, as every change to the map does.
        var garden = await MapPlaces.GardenAsync(db, ct);
        // Then its bed, and only then this: whoever removes a bed takes them in that order too. Pressed twice, the second waits for the first and finds it done.
        var mine = db.MapMoves.AsNoTracking().Where(m => m.Id == id && m.MovedBy == who);
        if (await mine.Select(m => (Guid?)m.BedId).FirstOrDefaultAsync(ct) is not { } its || await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {its} FOR UPDATE").FirstOrDefaultAsync(ct) is not { } bed
            || await mine.FirstOrDefaultAsync(ct) is not { } move) return new();
        await db.MapMoves.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        var why = bed.UpdatedAt != move.MadeRevision ? "It's been changed since, so that can't be undone."
            : !Fits(move.Before, garden) ? "The garden has been made smaller since, so that can't be undone."
            : move.Added && await db.Plantings.AnyAsync(p => p.BedId == bed.Id, ct) ? "Something has been planted there since, so it stays." : "";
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

    private static bool Fits(BedPlace place, GardenEntity? garden) => place is not { XCm: { } x, YCm: { } y } || (garden is not null && MapGeometry.Inside(x, y, garden.WidthCm, garden.LengthCm));

    private async Task<Bed> ReadAsync(BedEntity bed, CancellationToken ct) =>
        BedGrpcService.ToContract(bed, await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && p.BedId == bed.Id).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct), clock.Today);

    private static Contracts.Garden.V1.Garden ToContract(GardenEntity g) => new() { WidthCm = g.WidthCm, LengthCm = g.LengthCm, NorthDeg = g.NorthDeg, Revision = Revisions.Of(g.UpdatedAt) };
}
