using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class BedGrpcService(PotagerDbContext db, GardenClock clock) : BedService.BedServiceBase
{
    public override async Task<ListBedsResponse> ListBeds(ListBedsRequest request, ServerCallContext context)
    {
        var beds = await db.Beds.AsNoTracking().OrderBy(b => b.NameKey).ToListAsync(context.CancellationToken);
        var growing = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && p.BedId != null).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(context.CancellationToken)).ToLookup(p => p.BedId!.Value);
        return new() { Beds = { beds.Select(b => ToContract(b, growing[b.Id], clock.Today)) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreateBedResponse> CreateBed(CreateBedRequest request, ServerCallContext context)
    {
        var bed = new BedEntity { Id = Guid.CreateVersion7(), AddedOn = clock.Today };
        await SaveAsync(bed, request.Bed, context.CancellationToken, add: true);
        return new() { Bed = ToContract(bed, [], clock.Today) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdateBedResponse> UpdateBed(UpdateBedRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Bed?.Id ?? "", "Bed");
        var bed = await db.Beds.FirstOrDefaultAsync(b => b.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Bed");
        await SaveAsync(bed, request.Bed!, context.CancellationToken);
        var growing = await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && p.BedId == id).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        return new() { Bed = ToContract(bed, growing, clock.Today) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeleteBedResponse> DeleteBed(DeleteBedRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Bed");
        // Its row is held first: whatever is being planted in it has either finished, and is seen here, or waits and finds it gone.
        await using var held = await db.Database.BeginTransactionAsync(context.CancellationToken);
        if (await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {id} FOR UPDATE").AsNoTracking().FirstOrDefaultAsync(context.CancellationToken) is null) throw Rpc.NotFound("Bed");
        if (await db.Plantings.AnyAsync(p => p.BedId == id && p.FinishedOn == null, context.CancellationToken)) Problems.Throw("id", "Something is still growing there. Finish it first.");
        await db.Beds.Where(b => b.Id == id).ExecuteDeleteAsync(context.CancellationToken);
        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        await held.CommitAsync(context.CancellationToken);
        return new();
    }

    private async Task SaveAsync(BedEntity bed, Bed? said, CancellationToken ct, bool add = false)
    {
        said ??= new();
        var problems = new Problems();
        (bed.Name, bed.NameKey) = problems.Name(said.Name, "Give it a name.");
        problems.Check(Enum.IsDefined(said.Kind), "kind", "Choose a bed, a pot or a tree.");
        problems.Check(Enum.IsDefined(said.Sun), "sun", "Choose full sun, part shade or shade.");
        bed.Kind = (short)(said.Kind == BedKind.Unspecified ? BedKind.Bed : said.Kind);
        bed.Sun = (short)said.Sun;
        bed.Size = problems.Text(said.Size, "size", 60);
        bed.Note = problems.Text(said.Note, "note", 500);
        bed.WaterEveryDays = problems.Number(said.WaterEveryDays, "water_every_days", 60);
        bed.FeedEveryWeeks = problems.Number(said.FeedEveryWeeks, "feed_every_weeks", 52);
        problems.Throw();
        bed.UpdatedAt = clock.Now;
        if (add) db.Beds.Add(bed);
        await db.SaveNamedAsync("Bed", bed.Name, ct);
    }

    internal static Bed ToContract(BedEntity b, IEnumerable<PlantingEntity> growing, DateOnly today) => new()
    {
        Id = b.Id.ToString(), Name = b.Name, Kind = (BedKind)b.Kind, Size = b.Size, Sun = (Sun)b.Sun, Note = b.Note, WaterEveryDays = b.WaterEveryDays ?? 0, FeedEveryWeeks = b.FeedEveryWeeks ?? 0,
        Growing = { growing.Select(p => new Growing { PlantingId = p.Id.ToString(), PlantName = p.Plant.Name, ReadyOn = p.ReadyOn.Day(), Ready = PlantingRules.IsReady(p.ReadyOn, p.FinishedOn, today) }) },
    };
}
