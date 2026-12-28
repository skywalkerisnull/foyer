using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class PlantingGrpcService(PotagerDbContext db, GardenClock clock, INotifier notifier) : PlantingService.PlantingServiceBase
{
    private const string Gone = "It's been removed. Choose another.", Changed = "Someone changed this while you had it open. Look at it as it is now, then save again if yours is still right.";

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
        var (said, ct) = (request.Planting ?? new(), context.CancellationToken);
        var id = Guid.CreateVersion7();
        if (said.Id.Length > 0)
        {
            if (!Guid.TryParse(said.Id, out id) || id == Guid.Empty) Problems.Throw("id", "That isn't an id.");
            if (await BeforeAsync(id, said, ct) is { } before) return new() { Planting = ToContract(before) };
        }

        var planting = new PlantingEntity { Id = id };
        try
        {
            await SaveAsync(planting, said, add: true, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            planting = await BeforeAsync(id, said, ct) ?? throw Rpc.NotFound("Planting");
        }

        return new() { Planting = ToContract(planting) };
    }

    /// <summary>The same planting, sent before: its answer was lost, or a button was pressed twice. Anything else under its id is refused rather than lost.</summary>
    private async Task<PlantingEntity?> BeforeAsync(Guid id, Planting said, CancellationToken ct)
    {
        if (await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).FirstOrDefaultAsync(p => p.Id == id, ct) is not { } before) return null;
        var same = Guid.TryParse(said.PlantId, out var plant) && plant == before.PlantId && Guid.TryParse(said.BedId, out var bed) && bed == before.BedId
            && (said.StartedOn.Length == 0 || said.StartedOn == before.StartedOn.Day()) && said.Note.Trim() == before.Note;
        if (!same) Problems.Throw("id", "That one's already saved. Save again to record this as well.");
        return before;
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdatePlantingResponse> UpdatePlanting(UpdatePlantingRequest request, ServerCallContext context)
    {
        var planting = await FindAsync(request.Planting?.Id ?? "", context.CancellationToken);
        if (request.Planting!.Revision is { Length: > 0 } read && read != Revision(planting)) Problems.Throw("revision", Changed);
        var was = planting.ReadyOn;
        await SaveAsync(planting, request.Planting, add: false, context.CancellationToken);
        if (planting.ReadyOn != was || planting.FinishedOn is not null) await WithdrawAsync(planting.Id);
        return new() { Planting = ToContract(planting) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<FinishPlantingResponse> FinishPlanting(FinishPlantingRequest request, ServerCallContext context)
    {
        var planting = await FindAsync(request.Id, context.CancellationToken);
        // Pressed twice, or by two people: the first said it.
        if (planting.FinishedOn is not null) return new() { Planting = ToContract(planting) };
        var problems = new Problems();
        var on = problems.Day(request.FinishedOn, "finished_on") ?? clock.Today;
        problems.Check(request.Outcome != Outcome.Unspecified && Enum.IsDefined(request.Outcome), "outcome", "Say how it went.");
        foreach (var (field, says) in PlantingRules.Check(planting.StartedOn, null, on, clock.Today)) problems.Add(field, says);
        planting.Note = problems.Text($"{planting.Note}\n{request.Note}", "note", 500);
        problems.Throw();
        (planting.FinishedOn, planting.Outcome, planting.UpdatedAt) = (on, (short)request.Outcome, Now);
        try
        {
            await db.SaveChangesAsync(context.CancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Changed, finished or removed a moment ago. Start again from what's there.
            db.ChangeTracker.Clear();
            return await FinishPlanting(request, context);
        }

        await WithdrawAsync(planting.Id);

        return new() { Planting = ToContract(planting) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeletePlantingResponse> DeletePlanting(DeletePlantingRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Planting");
        if (await db.Plantings.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Planting");
        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        await WithdrawAsync(id);
        return new();
    }

    /// <summary>Takes what people were told of it off their lists. It's saved by now, so whoever asked may have gone.</summary>
    private Task WithdrawAsync(Guid planting) => notifier.WithdrawAsync(PotagerModule.Id, Notifications.ReadyNotices.About(planting.ToString()), ct: CancellationToken.None);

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
        // Held until this is saved, so it can't be removed with something growing in it.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        BedEntity? bed = null;
        if (said.BedId.Length > 0)
        {
            bed = Guid.TryParse(said.BedId, out var bedId) ? await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {bedId} FOR SHARE").FirstOrDefaultAsync(ct) : null;
            problems.Check(bed is not null, "bed_id", Gone);
        }

        problems.Check(Enum.IsDefined(said.Start), "start", "Choose how it was started.");
        var given = problems.Day(said.StartedOn, "started_on");
        var started = given ?? (add ? clock.Today : planting.StartedOn);
        var ready = problems.Day(said.ReadyOn, "ready_on") ?? PlantingRules.ExpectedReady(started, plant?.DaysFrom);
        var finished = problems.Day(said.FinishedOn, "finished_on");
        problems.Check(said.BedId.Length > 0 || (finished is not null && !add), "bed_id", "Choose where it's growing.");
        problems.Check(Enum.IsDefined(said.Outcome), "outcome", "Say how it went.");
        foreach (var (field, says) in PlantingRules.Check(started, ready, finished, clock.Today)) problems.Add(field, says);
        planting.Note = problems.Text(said.Note, "note", 500);
        problems.Throw();

        (planting.Plant, planting.PlantId, planting.Bed, planting.BedId) = (plant!, plant!.Id, bed, bed?.Id);
        (planting.StartedOn, planting.ReadyOn, planting.FinishedOn) = (started, ready, finished);
        planting.Start = said.Start == Start.Unspecified ? plant.Start : (short)said.Start;
        planting.Outcome = finished is null ? (short)0 : (short)said.Outcome;
        planting.UpdatedAt = Now;
        if (add) db.Plantings.Add(planting);
        try
        {
            await db.SaveLinkedAsync("plant_id", Gone, ct);
            await held.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (!await db.Plantings.AsNoTracking().AnyAsync(p => p.Id == planting.Id, ct)) throw Rpc.NotFound("Planting");
            Problems.Throw("revision", Changed);
        }
    }

    /// <summary>To the microsecond, as it's stored, so what's answered now and what's read later are the same revision.</summary>
    private DateTimeOffset Now => new(clock.Now.UtcTicks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

    private static string Revision(PlantingEntity p) => (p.UpdatedAt.UtcTicks / TimeSpan.TicksPerMicrosecond).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Planting ToContract(PlantingEntity p) => new()
    {
        Id = p.Id.ToString(), PlantId = p.PlantId.ToString(), PlantName = p.Plant.Name, BedId = p.BedId?.ToString() ?? "", BedName = p.Bed?.Name ?? "", StartedOn = p.StartedOn.Day(), Start = (Start)p.Start,
        ReadyOn = p.ReadyOn.Day(), Ready = PlantingRules.IsReady(p.ReadyOn, p.FinishedOn, clock.Today), FinishedOn = p.FinishedOn.Day(), Outcome = (Outcome)p.Outcome, Note = p.Note, Revision = Revision(p),
    };
}
