using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class SupportGrpcService(PotagerDbContext db, GardenClock clock, Supports supports) : SupportService.SupportServiceBase
{
    private const int Least = 10, Most = 600;

    public override async Task<ListSupportsResponse> ListSupports(ListSupportsRequest request, ServerCallContext context)
    {
        var now = await supports.NowAsync(context.CancellationToken);
        return new() { Supports = { now.All.Select(s => ToContract(s, now)) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreateSupportResponse> CreateSupport(CreateSupportRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Support ?? new(), context.CancellationToken);
        var id = Guid.CreateVersion7();
        if (said.Id.Length > 0)
        {
            if (!Guid.TryParse(said.Id, out id) || id == Guid.Empty) Problems.Throw("id", "That isn't an id.");
            if (await BeforeAsync(id, said, ct) is { } before) return new() { Support = before };
        }

        var support = new SupportEntity { Id = id, AddedAt = clock.Now };
        db.Supports.Add(support);
        try
        {
            if (!await SaveAsync(support, said, ct, request.PlantingId))
            {
                db.ChangeTracker.Clear();
                return new() { Support = await BeforeAsync(id, said, ct) ?? throw Rpc.NotFound("Support") };
            }
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return new() { Support = await BeforeAsync(id, said, ct) ?? throw Rpc.NotFound("Support") };
        }

        return new() { Support = await AnswerAsync(id, ct) };
    }

    /// <summary>The same one, sent before. Anything else under its id is refused rather than lost.</summary>
    private async Task<Support?> BeforeAsync(Guid id, Support said, CancellationToken ct)
    {
        var now = await supports.NowAsync(ct);
        if (now.All.FirstOrDefault(s => s.Id == id) is not { } its) return null;
        var before = ToContract(its, now);
        var there = said.BedId.Length > 0 ? said.BedId == before.BedId && (said.Along == Edge.Unspecified || said.Along == before.Along)
            : before.BedId.Length == 0 && (said.AreaId.Length == 0 || said.AreaId == before.AreaId) && (said.X1Cm, said.Y1Cm, said.X2Cm, said.Y2Cm) == (before.X1Cm, before.Y1Cm, before.X2Cm, before.Y2Cm);
        if (!there || Problems.Tidy(said.Name).Name != before.Name || said.Kind != before.Kind || said.HeightCm != before.HeightCm || (said.BlocksSun || said.Kind == SupportKind.Wall) != before.BlocksSun || said.Note.Trim() != before.Note)
            Problems.Throw("id", "That one's already saved. Save again to add this as well.");
        return before;
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdateSupportResponse> UpdateSupport(UpdateSupportRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Support ?? new(), context.CancellationToken);
        var id = Rpc.Id(said.Id, "Support");
        var support = await db.Supports.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw Rpc.NotFound("Support");
        if (said.Revision.Length > 0 && said.Revision != Revisions.Of(support.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        await SaveAsync(support, said, ct);
        return new() { Support = await AnswerAsync(id, ct) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeleteSupportResponse> DeleteSupport(DeleteSupportRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Support");
        if (await db.Supports.Where(s => s.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Support");
        return new();
    }

    /// <param name="planting">What's to climb it.</param>
    /// <returns>False when a second press found it there already.</returns>
    private async Task<bool> SaveAsync(SupportEntity support, Support said, CancellationToken ct, string planting = "")
    {
        var problems = new Problems();
        // Held until this is saved: an area isn't made smaller, or a bed removed, under it.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var areas = await MapPlaces.AreasAsync(db, ct);
        support.Name = Problems.Tidy(problems.Text(said.Name, "name", 60)).Name;
        problems.Check(said.Kind != SupportKind.Unspecified && Enum.IsDefined(said.Kind), "kind", "Choose what it is.");
        problems.Check(said.HeightCm is >= Least and <= Most, "height_cm", "Between 10 cm and 6 metres.");
        (support.Kind, support.HeightCm, support.BlocksSun) = ((short)said.Kind, (short)Math.Clamp(said.HeightCm, Least, Most), said.BlocksSun || said.Kind == SupportKind.Wall);
        support.Note = problems.Text(said.Note, "note", 500);
        if (said.BedId.Length > 0)
        {
            var bed = Guid.TryParse(said.BedId, out var id) ? await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {id} FOR SHARE").AsNoTracking().FirstOrDefaultAsync(ct) : null;
            problems.Check(bed is not null, "bed_id", "It's been removed. Choose another.");
            if (bed is not null)
            {
                var side = Side(problems, said.Along, bed, areas, support.BedId == bed.Id ? support.Side : null);
                (support.BedId, support.Side, support.AreaId, support.X1Cm, support.Y1Cm, support.X2Cm, support.Y2Cm) = (bed.Id, (short)side, null, null, null, null, null);
            }
        }
        else
        {
            var area = said.AreaId.Length > 0 ? areas.FirstOrDefault(a => a.Id.ToString() == said.AreaId) : areas.Count == 1 ? areas[0] : null;
            if (area is null) problems.Add("area_id", areas.Count == 0 ? "Say how big the garden is first, or put it on a bed." : said.AreaId.Length > 0 ? "That area isn't there any more." : "Say which area, or which bed it's on.");
            else
            {
                problems.Check(MapGeometry.Inside(said.X1Cm, said.Y1Cm, area.WidthCm, area.LengthCm), "x1_cm", "Its first end has to be on the map.");
                problems.Check(MapGeometry.Inside(said.X2Cm, said.Y2Cm, area.WidthCm, area.LengthCm), "x2_cm", "Its other end has to be on the map.");
                (support.BedId, support.Side, support.AreaId, support.X1Cm, support.Y1Cm, support.X2Cm, support.Y2Cm) = (null, null, area.Id, said.X1Cm, said.Y1Cm, said.X2Cm, said.Y2Cm);
            }
        }

        if (planting.Length > 0)
        {
            var climber = Guid.TryParse(planting, out var key) ? await db.Plantings.FromSql($"SELECT * FROM potager.plantings WHERE id = {key} FOR UPDATE").FirstOrDefaultAsync(ct) : null;
            // The first press held the planting till it was saved.
            if (climber?.SupportId == support.Id) return false;
            if (climber is not { FinishedOn: null }) problems.Add("planting_id", "What it's for has been finished or removed. Save again to add it by itself.");
            else if (climber.SupportId is not null) problems.Add("planting_id", "What it's for has something to climb now. Save again to add this one by itself.");
            else (climber.Support, climber.BeforeSupports, climber.UpdatedAt) = (support, false, MapPlaces.After(climber.UpdatedAt, clock.Now));
        }

        problems.Throw();
        support.UpdatedAt = MapPlaces.After(support.UpdatedAt, clock.Now);
        try
        {
            await db.SaveLinkedAsync("bed_id", "It's been removed. Choose another.", ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (!await db.Supports.AsNoTracking().AnyAsync(s => s.Id == support.Id, ct)) throw Rpc.NotFound("Support");
            Problems.Throw("revision", Revisions.Changed);
        }

        await held.CommitAsync(ct);
        return true;
    }

    /// <param name="was">The side it's along now, on this bed.</param>
    private static Side Side(Problems problems, Edge along, BedEntity bed, IReadOnlyList<AreaEntity> areas, short? was)
    {
        problems.Check(Enum.IsDefined(along), "along", "Choose which edge.");
        if (along == Edge.Middle || bed.Round())
        {
            problems.Check(along is Edge.Middle or Edge.Unspecified, "along", $"{bed.Name} is round, so it goes in the middle.");
            return Rules.Side.Middle;
        }

        if (along == Edge.Unspecified)
        {
            if (was is { } side) return (Side)side;
            problems.Add("along", "Choose which edge.");
        }
        else if (new AreaNames(areas).Up(bed) is { } up) return Enum.IsDefined(along) ? SupportPlaces.Facing((int)along - 1, up) : Rules.Side.Middle;
        else problems.Add("along", $"{bed.Name} isn't on the map, so only its middle can be said.");
        return Rules.Side.Middle;
    }

    private async Task<Support> AnswerAsync(Guid id, CancellationToken ct)
    {
        var now = await supports.NowAsync(ct);
        return ToContract(now.All.FirstOrDefault(s => s.Id == id) ?? throw Rpc.NotFound("Support"), now);
    }

    internal static Support ToContract(SupportEntity s, SupportsNow now)
    {
        var support = new Support
        {
            Id = s.Id.ToString(), Name = s.Name, Called = SupportText.Called(s, now.Areas), Kind = (SupportKind)s.Kind, BedId = s.BedId?.ToString() ?? "", BedName = s.Bed?.Name ?? "", Along = SupportText.Along(s, now.Areas),
            AreaId = SupportText.AreaOf(s)?.ToString() ?? "", HeightCm = s.HeightCm, BlocksSun = s.BlocksSun, Note = s.Note, Revision = Revisions.Of(s.UpdatedAt),
            Climbing = { now.On(s).Select(p => new Climbing { PlantingId = p.Id.ToString(), PlantName = p.Plant.Name, BedName = p.Bed!.Name }) },
        };
        static int Whole(double cm) => (int)Math.Round(cm, MidpointRounding.AwayFromZero);
        if (SupportText.Ends(s) is { } at) (support.X1Cm, support.Y1Cm, support.X2Cm, support.Y2Cm, support.LengthCm) = (Whole(at.X1), Whole(at.Y1), Whole(at.X2), Whole(at.Y2), Whole(at.Length));
        return support;
    }
}
