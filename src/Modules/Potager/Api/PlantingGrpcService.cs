using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class PlantingGrpcService(PotagerDbContext db, GardenClock clock) : PlantingService.PlantingServiceBase
{
    private const string Gone = "It's been removed. Choose another.";

    public override async Task<ListPlantingsResponse> ListPlantings(ListPlantingsRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        var (from, to) = (problems.Day(request.ReadyFrom, "ready_from"), problems.Day(request.ReadyTo, "ready_to"));
        problems.Throw();
        var asked = db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).AsQueryable();
        if (request.Growing) asked = asked.Where(p => p.FinishedOn == null);
        if (from is not null) asked = asked.Where(p => p.ReadyOn >= from);
        if (to is not null) asked = asked.Where(p => p.ReadyOn <= to);
        var found = await asked.OrderByDescending(p => p.StartedOn).ThenByDescending(p => p.Id).ToListAsync(context.CancellationToken);
        return new() { Plantings = { found.Select(ToContract) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreatePlantingResponse> CreatePlanting(CreatePlantingRequest request, ServerCallContext context)
    {
        var said = request.Planting ?? new();
        var planting = new PlantingEntity { Id = Guid.CreateVersion7() };
        if (said.BedId.Length == 0) Problems.Throw("bed_id", "Choose where it's going.");
        await SaveAsync(planting, said, add: true, context.CancellationToken);
        return new() { Planting = ToContract(planting) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdatePlantingResponse> UpdatePlanting(UpdatePlantingRequest request, ServerCallContext context)
    {
        var planting = await FindAsync(request.Planting?.Id ?? "", context.CancellationToken);
        await SaveAsync(planting, request.Planting!, add: false, context.CancellationToken);
        return new() { Planting = ToContract(planting) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<FinishPlantingResponse> FinishPlanting(FinishPlantingRequest request, ServerCallContext context)
    {
        var planting = await FindAsync(request.Id, context.CancellationToken);
        var problems = new Problems();
        var on = problems.Day(request.FinishedOn, "finished_on") ?? clock.Today;
        problems.Check(request.Outcome != Outcome.Unspecified && Enum.IsDefined(request.Outcome), "outcome", "Say how it went.");
        foreach (var (field, says) in PlantingRules.Check(planting.StartedOn, null, on, clock.Today)) problems.Add(field, says);
        planting.Note = problems.Text($"{planting.Note}\n{request.Note}", "note", 500);
        problems.Throw();
        (planting.FinishedOn, planting.Outcome, planting.UpdatedAt) = (on, (short)request.Outcome, clock.Now);
        await db.SaveChangesAsync(context.CancellationToken);
        return new() { Planting = ToContract(planting) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeletePlantingResponse> DeletePlanting(DeletePlantingRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Planting");
        if (await db.Plantings.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Planting");
        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        return new();
    }

    private async Task<PlantingEntity> FindAsync(string id, CancellationToken ct)
    {
        var key = Rpc.Id(id, "Planting");
        return await db.Plantings.Include(p => p.Plant).Include(p => p.Bed).FirstOrDefaultAsync(p => p.Id == key, ct) ?? throw Rpc.NotFound("Planting");
    }

    private async Task SaveAsync(PlantingEntity planting, Planting said, bool add, CancellationToken ct)
    {
        var problems = new Problems();
        var plant = Guid.TryParse(said.PlantId, out var plantId) ? await db.Plants.FirstOrDefaultAsync(p => p.Id == plantId, ct) : null;
        problems.Check(plant is not null, "plant_id", said.PlantId.Length == 0 ? "Choose a plant." : Gone);
        BedEntity? bed = null;
        if (said.BedId.Length > 0)
        {
            bed = Guid.TryParse(said.BedId, out var bedId) ? await db.Beds.FirstOrDefaultAsync(b => b.Id == bedId, ct) : null;
            problems.Check(bed is not null, "bed_id", Gone);
        }

        problems.Check(Enum.IsDefined(said.Start), "start", "Choose how it was started.");
        var given = problems.Day(said.StartedOn, "started_on");
        var started = given ?? (add ? clock.Today : planting.StartedOn);
        var ready = problems.Day(said.ReadyOn, "ready_on") ?? PlantingRules.ExpectedReady(started, plant?.DaysFrom);
        var finished = problems.Day(said.FinishedOn, "finished_on");
        problems.Check(Enum.IsDefined(said.Outcome), "outcome", "Say how it went.");
        foreach (var (field, says) in PlantingRules.Check(started, ready, finished, clock.Today)) problems.Add(field, says);
        planting.Note = problems.Text(said.Note, "note", 500);
        problems.Throw();

        (planting.Plant, planting.PlantId, planting.Bed, planting.BedId) = (plant!, plant!.Id, bed, bed?.Id);
        (planting.StartedOn, planting.ReadyOn, planting.FinishedOn) = (started, ready, finished);
        planting.Start = said.Start == Start.Unspecified ? plant.Start : (short)said.Start;
        planting.Outcome = finished is null ? (short)0 : (short)said.Outcome;
        planting.UpdatedAt = clock.Now;
        if (add) db.Plantings.Add(planting);
        await db.SaveLinkedAsync("bed_id", Gone, ct);
    }

    private Planting ToContract(PlantingEntity p) => new()
    {
        Id = p.Id.ToString(), PlantId = p.PlantId.ToString(), PlantName = p.Plant.Name, BedId = p.BedId?.ToString() ?? "", BedName = p.Bed?.Name ?? "", StartedOn = p.StartedOn.Day(), Start = (Start)p.Start,
        ReadyOn = p.ReadyOn.Day(), Ready = PlantingRules.IsReady(p.ReadyOn, p.FinishedOn, clock.Today), FinishedOn = p.FinishedOn.Day(), Outcome = (Outcome)p.Outcome, Note = p.Note,
    };
}
