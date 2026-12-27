using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Links;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class HarvestGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, MisePantry pantry) : HarvestService.HarvestServiceBase
{
    public override async Task<ListHarvestsResponse> ListHarvests(ListHarvestsRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.User(), context.CancellationToken);
        var problems = new Problems();
        var season = GardenSeason.Of(problems.Day(request.On, "on") ?? clock.Today);
        problems.Throw();
        var picked = await Whole().Where(h => h.PickedOn >= season.From && h.PickedOn <= season.To).OrderByDescending(h => h.PickedOn).ThenByDescending(h => h.Id).ToListAsync(ct);
        var who = await gardeners.WhoAsync(user, ct);
        return new()
        {
            Season = new Season { Name = season.Name, From = season.From.Day(), To = season.To.Day() },
            Harvests = { picked.Select(h => ToContract(h, MayDelete(h, who, user))) },
            Totals = { HarvestRules.Totals(picked.Select(h => new Picked(h.PlantId, h.Plant.Name, h.Amount, (Measure)h.Unit))).Select(t => new HarvestTotal { PlantId = t.PlantId.ToString(), PlantName = t.Plant, Amount = (double)t.Amount, Unit = (HarvestUnit)t.Unit }) },
            Pantry = user.May(PotagerPolicies.Harvests) ? await pantry.StateAsync(user, ct) : Pantry.Unspecified,
        };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<RecordHarvestResponse> RecordHarvest(RecordHarvestRequest request, ServerCallContext context)
    {
        var (said, user, ct) = (request.Harvest ?? new(), context.User(), context.CancellationToken);
        var problems = new Problems();
        var planting = Guid.TryParse(said.PlantingId, out var plantingId) ? await db.Plantings.Include(p => p.Plant).Include(p => p.Bed).FirstOrDefaultAsync(p => p.Id == plantingId, ct) : null;
        problems.Check(said.PlantingId.Length == 0 || planting is not null, "planting_id", "It's been removed. Choose another.");
        var plant = planting?.Plant ?? (Guid.TryParse(said.PlantId, out var plantId) ? await db.Plants.FirstOrDefaultAsync(p => p.Id == plantId, ct) : null);
        problems.Check(plant is not null, "plant_id", "Choose what was picked.");
        var on = problems.Day(said.PickedOn, "picked_on") ?? clock.Today;
        problems.Check(on <= clock.Today, "picked_on", "That day hasn't come yet.");
        problems.Check(planting is null || on >= planting.StartedOn, "picked_on", "That's before it went in.");
        var good = double.IsFinite(said.Amount) && said.Amount > 0 && said.Amount <= (double)HarvestRules.Most;
        var amount = good ? Math.Round((decimal)said.Amount, 3) : 0;
        problems.Check(amount > 0, "amount", "Say how much: more than nothing.");
        problems.Check(said.Unit != HarvestUnit.Unspecified && Enum.IsDefined(said.Unit), "unit", "Choose grams, kilograms, how many or bunches.");
        var note = problems.Text(said.Note, "note", 500);
        var id = Guid.Empty;
        problems.Check(said.Id.Length == 0 || (Guid.TryParse(said.Id, out id) && id != Guid.Empty), "id", "That isn't an id.");
        problems.Throw();

        // An assistant has Mise's own tool, so nothing is left waiting for it.
        var wanted = request.PutInPantry && !user.IsAssistant() && HarvestRules.ForPantry(on, clock.Today);
        var harvest = new HarvestEntity
        {
            Id = id == Guid.Empty ? Guid.CreateVersion7() : id, Plant = plant!, PlantId = plant!.Id, Planting = planting, PlantingId = planting?.Id, PickedOn = on, Amount = amount, Unit = (short)said.Unit, Note = note,
            PickedBy = await gardeners.WhoAsync(user, ct), PantryWanted = wanted, RecordedAt = clock.Now,
        };
        var before = id == Guid.Empty ? null : await BeforeAsync(harvest, ct);
        if (before is null)
        {
            db.Harvests.Add(harvest);
            try
            {
                await db.SaveLinkedAsync("plant_id", "It's been removed. Choose another.", ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                before = await BeforeAsync(harvest, ct) ?? throw Rpc.NotFound("Harvest");
            }
        }

        // Theirs is saved. Whatever Mise says, or doesn't, it stays.
        var went = wanted ? await PutAsync(before ?? harvest, owned: true, context) : Pantry.Unspecified;
        return new() { Harvest = await AgainAsync(harvest.Id, context), Pantry = went };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<PutHarvestInPantryResponse> PutHarvestInPantry(PutHarvestInPantryRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Harvest");
        var harvest = await db.Harvests.AsNoTracking().Include(h => h.Plant).FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        var who = await gardeners.WhoAsync(context.User(), context.CancellationToken);
        var went = await PutAsync(harvest, who is not null && harvest.PickedBy == who, context);
        return new() { Harvest = await AgainAsync(id, context), Pantry = went };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<DeleteHarvestResponse> DeleteHarvest(DeleteHarvestRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Harvest");
        var harvest = await db.Harvests.FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        if (!MayDelete(harvest, await gardeners.WhoAsync(context.User(), context.CancellationToken), context.User())) throw new RpcException(new Status(StatusCode.PermissionDenied, "Someone else recorded that one."));
        if (await db.Harvests.Where(h => h.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Harvest");
        return new();
    }

    /// <param name="context">Who's asking.</param>
    /// <param name="harvest">As it's stored.</param>
    /// <param name="owned">Whether it's this person's to stop waiting for. Someone Mise is closed to, or refuses, says nothing about another's harvest.</param>
    private async Task<Pantry> PutAsync(HarvestEntity harvest, bool owned, ServerCallContext context)
    {
        var (ct, plant) = (context.CancellationToken, harvest.PlantId);
        if (!HarvestRules.ForPantry(harvest.PickedOn, clock.Today)) return Pantry.Unspecified;
        var note = HarvestRules.PantryNote(harvest.PickedOn, harvest.Amount, (Measure)harvest.Unit);
        // Ours is the last one Mise confirmed, or one it may have taken without our hearing.
        var tried = (await db.Harvests.AsNoTracking().Where(h => h.PlantId == plant && h.PantryWanted).Select(h => new { h.PickedOn, h.Amount, h.Unit }).ToListAsync(ct)).Select(h => HarvestRules.PantryNote(h.PickedOn, h.Amount, (Measure)h.Unit))
            .Append(harvest.Plant.PantryNote).Append(note).ToHashSet(StringComparer.Ordinal);
        var went = await pantry.PutAsync(context.User(), new(harvest.Plant.Name, note, harvest.Plant.PantryPickedOn > harvest.PickedOn, tried.Contains), ct);
        if (went == Pantry.Ready)
        {
            await db.Harvests.Where(h => h.Id == harvest.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.PantryWanted, true).SetProperty(h => h.InPantryAt, clock.Now), ct);
            await db.Plants.Where(p => p.Id == plant && (p.PantryPickedOn == null || p.PantryPickedOn <= harvest.PickedOn)).ExecuteUpdateAsync(s => s.SetProperty(p => p.PantryNote, note).SetProperty(p => p.PantryPickedOn, harvest.PickedOn), ct);
        }
        else if (went == Pantry.NotAnswering || owned)
        {
            await db.Harvests.Where(h => h.Id == harvest.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.PantryWanted, went == Pantry.NotAnswering), ct);
        }

        return went;
    }

    /// <summary>The same harvest, sent before: a button pressed twice, or a page sent again. Anything else under its id is refused rather than lost.</summary>
    private async Task<HarvestEntity?> BeforeAsync(HarvestEntity now, CancellationToken ct)
    {
        if (await db.Harvests.AsNoTracking().Include(h => h.Plant).FirstOrDefaultAsync(h => h.Id == now.Id, ct) is not { } before) return null;
        if ((before.PlantId, before.PlantingId, before.PickedOn, before.Amount, before.Unit, before.Note, before.PickedBy) != (now.PlantId, now.PlantingId, now.PickedOn, now.Amount, now.Unit, now.Note, now.PickedBy))
        {
            Problems.Throw("id", "That one's already saved. Save again to record this as well.");
        }

        return before;
    }

    private IQueryable<HarvestEntity> Whole() => db.Harvests.AsNoTracking().Include(h => h.Plant).Include(h => h.Planting!.Bed).Include(h => h.Person);

    private async Task<Harvest> AgainAsync(Guid id, ServerCallContext context)
    {
        var harvest = await Whole().FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        return ToContract(harvest, MayDelete(harvest, await gardeners.WhoAsync(context.User(), context.CancellationToken), context.User()));
    }

    /// <summary>Your own, or anyone's for whoever looks after the garden.</summary>
    private static bool MayDelete(HarvestEntity h, Guid? who, System.Security.Claims.ClaimsPrincipal user) => user.May(PotagerPolicies.Plan) || (user.May(PotagerPolicies.Harvests) && who is not null && h.PickedBy == who);

    private Harvest ToContract(HarvestEntity h, bool mayDelete) => new()
    {
        Id = h.Id.ToString(), PlantId = h.PlantId.ToString(), PlantName = h.Plant.Name, PlantingId = h.PlantingId?.ToString() ?? "", BedName = h.Planting?.Bed?.Name ?? "", PickedOn = h.PickedOn.Day(),
        Amount = (double)h.Amount, Unit = (HarvestUnit)h.Unit, Note = h.Note, PickedBy = h.Person?.Name ?? "", MayDelete = mayDelete, InPantry = h.InPantryAt is not null, PantryWaiting = h.PantryWanted && h.InPantryAt is null && HarvestRules.ForPantry(h.PickedOn, clock.Today), ForPantry = HarvestRules.ForPantry(h.PickedOn, clock.Today),
    };
}
