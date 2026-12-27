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
        problems.Throw();

        // An assistant has Mise's own tool, so nothing is left waiting for it.
        var wanted = request.PutInPantry && !user.IsAssistant();
        var harvest = new HarvestEntity
        {
            Id = Guid.CreateVersion7(), Plant = plant!, PlantId = plant!.Id, Planting = planting, PlantingId = planting?.Id, PickedOn = on, Amount = amount, Unit = (short)said.Unit, Note = note,
            PickedBy = await gardeners.WhoAsync(user, ct), PantryWanted = wanted, RecordedAt = clock.Now,
        };
        db.Harvests.Add(harvest);
        await db.SaveLinkedAsync("plant_id", "It's been removed. Choose another.", ct);
        // Theirs is saved. Whatever Mise says, or doesn't, it stays.
        var went = wanted ? await PutAsync(harvest, context) : Pantry.Unspecified;
        return new() { Harvest = await AgainAsync(harvest.Id, context), Pantry = went };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<PutHarvestInPantryResponse> PutHarvestInPantry(PutHarvestInPantryRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Harvest");
        var harvest = await db.Harvests.Include(h => h.Plant).FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        var went = await PutAsync(harvest, context);
        return new() { Harvest = await AgainAsync(id, context), Pantry = went };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<DeleteHarvestResponse> DeleteHarvest(DeleteHarvestRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Harvest");
        var harvest = await db.Harvests.FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        if (!MayDelete(harvest, await gardeners.WhoAsync(context.User(), context.CancellationToken), context.User())) throw new RpcException(new Status(StatusCode.PermissionDenied, "Someone else recorded that one."));
        db.Harvests.Remove(harvest);
        await db.SaveChangesAsync(context.CancellationToken);
        return new();
    }

    private async Task<Pantry> PutAsync(HarvestEntity harvest, ServerCallContext context)
    {
        var went = await pantry.PutAsync(context.User(), harvest.Plant.Name, $"Picked {harvest.PickedOn.ToString("d MMMM", System.Globalization.CultureInfo.GetCultureInfo("en-AU"))}: {HarvestRules.Say(harvest.Amount, (Measure)harvest.Unit)}", context.CancellationToken);
        // Only a Mise that's there but silent is worth coming back to.
        harvest.PantryWanted = went != Pantry.Unspecified;
        if (went == Pantry.Ready) harvest.InPantryAt = clock.Now;
        await db.SaveChangesAsync(context.CancellationToken);
        return went;
    }

    private IQueryable<HarvestEntity> Whole() => db.Harvests.AsNoTracking().Include(h => h.Plant).Include(h => h.Planting!.Bed).Include(h => h.Person);

    private async Task<Harvest> AgainAsync(Guid id, ServerCallContext context)
    {
        var harvest = await Whole().FirstAsync(h => h.Id == id, context.CancellationToken);
        return ToContract(harvest, MayDelete(harvest, await gardeners.WhoAsync(context.User(), context.CancellationToken), context.User()));
    }

    /// <summary>Your own, or anyone's for whoever looks after the garden.</summary>
    private static bool MayDelete(HarvestEntity h, Guid? who, System.Security.Claims.ClaimsPrincipal user) => user.May(PotagerPolicies.Plan) || (user.May(PotagerPolicies.Harvests) && who is not null && h.PickedBy == who);

    private static Harvest ToContract(HarvestEntity h, bool mayDelete) => new()
    {
        Id = h.Id.ToString(), PlantId = h.PlantId.ToString(), PlantName = h.Plant.Name, PlantingId = h.PlantingId?.ToString() ?? "", BedName = h.Planting?.Bed?.Name ?? "", PickedOn = h.PickedOn.Day(),
        Amount = (double)h.Amount, Unit = (HarvestUnit)h.Unit, Note = h.Note, PickedBy = h.Person?.Name ?? "", MayDelete = mayDelete, InPantry = h.InPantryAt is not null, PantryWaiting = h.PantryWanted && h.InPantryAt is null,
    };
}
