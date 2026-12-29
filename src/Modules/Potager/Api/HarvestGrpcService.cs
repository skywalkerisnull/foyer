using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Links;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class HarvestGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, MisePantry pantry, INotifier notifier, Sprayings sprayings, IFeatures features, ISettings settings) : HarvestService.HarvestServiceBase
{
    private int PantryDays => settings.Get(GardenSettings.ToPantryWithin);
    private static bool IsWaiting(HarvestEntity h) => h.PantryWanted && h.InPantryAt is null;

    public override async Task<ListHarvestsResponse> ListHarvests(ListHarvestsRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.User(), context.CancellationToken);
        var problems = new Problems();
        var season = GardenSeason.Of(problems.Day(request.On, "on") ?? clock.Today);
        problems.Throw();
        var picked = await Whole().Where(h => h.PickedOn >= season.From && h.PickedOn <= season.To).OrderByDescending(h => h.PickedOn).ThenByDescending(h => h.Id).ToListAsync(ct);
        var (everyone, who) = (await gardeners.EveryoneAsync(ct), await gardeners.WhoAsync(user, ct));
        var areas = await AreaNames.ReadAsync(db, ct);
        var sprayed = await sprayings.NowAsync(ct, season.From);
        return new()
        {
            Season = new Season { Name = season.Name, From = season.From.Day(), To = season.To.Day() },
            Harvests = { picked.Select(h => ToContract(h, everyone, MayDelete(h, who, user), areas, sprayed)) },
            Totals = { HarvestRules.Totals(picked.Select(h => new Picked(h.PlantId, h.Plant.Name, h.Amount, (Measure)h.Unit))).Select(t => new HarvestTotal { PlantId = t.PlantId.ToString(), PlantName = t.Plant, Amount = (double)t.Amount, Unit = (HarvestUnit)t.Unit }) },
            Pantry = user.May(PotagerPolicies.Harvests) ? await pantry.StateAsync(user, ct) : Pantry.Unspecified,
        };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<RecordHarvestResponse> RecordHarvest(RecordHarvestRequest request, ServerCallContext context)
    {
        var (said, user, ct) = (request.Harvest ?? new(), context.User(), context.CancellationToken);
        if (request.SaveSeed && !user.May(PotagerPolicies.Plan)) throw new RpcException(new Status(StatusCode.PermissionDenied, "The seed box is changed by whoever looks after the garden."));
        var hidden = request.SaveSeed && !features.On(Switches.Seeds);
        if (hidden && !request.Waited) Problems.Throw("save_seed", Switches.Says(Switches.Seeds));
        var problems = new Problems();
        var planting = Guid.TryParse(said.PlantingId, out var plantingId) ? await db.Plantings.Include(p => p.Plant).Include(p => p.Bed).FirstOrDefaultAsync(p => p.Id == plantingId, ct) : null;
        problems.Check(said.PlantingId.Length == 0 || planting is not null, "planting_id", "It's been removed. Choose another.");
        var plant = planting?.Plant ?? (Guid.TryParse(said.PlantId, out var plantId) ? await db.Plants.FirstOrDefaultAsync(p => p.Id == plantId, ct) : null);
        problems.Check(plant is not null, "plant_id", "Choose what was picked.");
        var tree = Guid.TryParse(said.TreeId, out var treeId) ? await db.Beds.AsNoTracking().FirstOrDefaultAsync(b => b.Id == treeId && (b.Kind == (short)BedKind.Tree || db.SprayBeds.Any(s => s.BedId == b.Id && s.Tree)), ct) : null;
        problems.Check(said.TreeId.Length == 0 || tree is not null, "tree_id", "It's been removed. Choose another.");
        problems.Check(said.TreeId.Length == 0 || said.PlantingId.Length == 0, "tree_id", "Choose what's growing there, or the tree: not both.");
        var on = problems.Day(said.PickedOn, "picked_on") ?? clock.Today;
        problems.Check(on <= clock.Today, "picked_on", "That day hasn't come yet.");
        problems.Check(planting is null || on >= planting.StartedOn, "picked_on", "That's before it went in.");
        var good = double.IsFinite(said.Amount) && said.Amount > 0 && said.Amount <= (double)HarvestRules.Most;
        var amount = good ? Math.Round((decimal)said.Amount, 3) : 0;
        problems.Check(!(said.Amount > (double)HarvestRules.Most), "amount", $"No more than {HarvestRules.Most:#,0} at a time.");
        problems.Check(amount > 0, "amount", "Say how much: more than nothing.");
        problems.Check(said.Unit != HarvestUnit.Unspecified && Enum.IsDefined(said.Unit), "unit", "Choose grams, kilograms, how many or bunches.");
        var note = problems.Text(said.Note, "note", 500);
        var id = Guid.Empty;
        problems.Check(said.Id.Length == 0 || (Guid.TryParse(said.Id, out id) && id != Guid.Empty), "id", "That isn't an id.");
        problems.Throw();

        // An assistant has Mise's own tool, so nothing is left waiting for it.
        var wanted = request.PutInPantry && !user.IsAssistant() && HarvestRules.ForPantry(on, clock.Today, PantryDays);
        // What a label says to leave, or may, is kept out of the kitchen.
        wanted = wanted && (await sprayings.NowAsync(ct, on)).Picked(new HarvestEntity { PlantId = plant!.Id, PlantingId = planting?.Id, TreeId = tree?.Id, PickedOn = on, RecordedAt = clock.Now }) is null;
        var harvest = new HarvestEntity
        {
            Id = id == Guid.Empty ? Guid.CreateVersion7() : id, Plant = plant!, PlantId = plant!.Id, Planting = planting, PlantingId = planting?.Id, TreeId = tree?.Id, PickedOn = on, Amount = amount, Unit = (short)said.Unit, Note = note,
            PickedBy = await gardeners.WhoAsync(user, ct), PantryWanted = wanted, RecordedAt = clock.Now,
        };
        SeedPacketEntity? kept = null;
        if (id == Guid.Empty || await BeforeAsync(harvest, ct) is null)
        {
            db.Harvests.Add(harvest);
            if (request.SaveSeed) db.SeedPackets.Add(kept = SeedGrpcService.Kept(plant!, planting, on, harvest.PickedBy, clock.Now));
            try
            {
                await db.SaveLinkedAsync("plant_id", "It's been removed. Choose another.", ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                _ = await BeforeAsync(harvest, ct) ?? throw Rpc.NotFound("Harvest");
                kept = null;
            }
        }

        if (planting is not null) await notifier.WithdrawAsync(PotagerModule.Id, Notifications.ReadyNotices.About(planting.Id.ToString()), ct: CancellationToken.None);
        // Theirs is saved. Whatever Mise says, or doesn't, it stays.
        var went = wanted ? await PutAsync(harvest.Id, owned: true, again: false, context) : Pantry.Unspecified;
        return new() { Harvest = await AgainAsync(harvest.Id, context), Pantry = went, SavedPacketId = kept?.Id.ToString() ?? "", SeedSays = hidden ? Switches.SeedKept : "" };
    }

    [Authorize(Policy = PotagerPolicies.Harvests)]
    public override async Task<PutHarvestInPantryResponse> PutHarvestInPantry(PutHarvestInPantryRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Harvest");
        var harvest = await db.Harvests.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        var who = await gardeners.WhoAsync(context.User(), context.CancellationToken);
        var went = await PutAsync(id, who is not null && harvest.PickedBy == who, again: true, context);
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

    /// <param name="id">A harvest that's been saved.</param>
    /// <param name="owned">Whether it's this person's to stop waiting for. Someone Mise is closed to, or refuses, says nothing about another's harvest.</param>
    /// <param name="again">Whether to ask even though it's in: they may have removed it there.</param>
    /// <param name="context">Who's asking.</param>
    private async Task<Pantry> PutAsync(Guid id, bool owned, bool again, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var plant = await db.Harvests.Where(h => h.Id == id).Select(h => (Guid?)h.PlantId).FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Harvest");
        // One at a time for a plant, so a button pressed twice waits for the first answer instead of racing it. Nobody else's change to the harvest is held up.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        await AloneAsync(db, plant, ct);
        var harvest = await db.Harvests.AsNoTracking().Include(h => h.Plant).FirstOrDefaultAsync(h => h.Id == id, ct) ?? throw Rpc.NotFound("Harvest");
        // There it would be "Ready to pick", which what's sprayed since isn't.
        var now = await sprayings.NowAsync(ct, harvest.PickedOn);
        if (!HarvestRules.ForPantry(harvest.PickedOn, clock.Today, PantryDays, IsWaiting(harvest)) || now.Picked(harvest) is not null || now.Withheld(harvest)) return Pantry.Unspecified;
        if (harvest.InPantryAt is not null && !again) return Pantry.Ready;
        // One that was removed was a mistake, and doesn't count.
        var newer = await db.Harvests.AnyAsync(h => h.PlantId == plant && h.InPantryAt != null && h.PickedOn > harvest.PickedOn, ct);
        var note = HarvestRules.PantryNote(harvest.PickedOn, harvest.Amount, (Measure)harvest.Unit);
        var ours = await OursAsync(db, plant, ct);
        ours.Add(note);
        var went = await pantry.PutAsync(context.User(), new(harvest.Plant.Name, note, newer, ours.Contains), ct);
        if (went == Pantry.Ready)
        {
            await db.Harvests.Where(h => h.Id == id).ExecuteUpdateAsync(s => s.SetProperty(h => h.PantryWanted, true).SetProperty(h => h.InPantryAt, clock.Now), ct);
            if (!newer) await db.Plants.Where(p => p.Id == plant).ExecuteUpdateAsync(s => s.SetProperty(p => p.PantryNote, note), ct);
        }
        else if (went == Pantry.NotAnswering || owned)
        {
            await db.Harvests.Where(h => h.Id == id).ExecuteUpdateAsync(s => s.SetProperty(h => h.PantryWanted, went == Pantry.NotAnswering), ct);
        }

        await held.CommitAsync(ct);
        return went;
    }

    /// <summary>One at a time for what Mise is told of a plant, until the transaction ends.</summary>
    internal static Task AloneAsync(PotagerDbContext db, Guid plant, CancellationToken ct) => db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"potager.pantry " + plant}, 0))", ct);

    /// <summary>The notes in Mise's pantry that are this part's: the last one Mise confirmed, or one it may have taken without our hearing.</summary>
    internal static async Task<HashSet<string>> OursAsync(PotagerDbContext db, Guid plant, CancellationToken ct) =>
        (await db.Harvests.AsNoTracking().Where(h => h.PlantId == plant && h.PantryWanted).Select(h => new { h.PickedOn, h.Amount, h.Unit }).ToListAsync(ct)).Select(h => HarvestRules.PantryNote(h.PickedOn, h.Amount, (Measure)h.Unit))
            .Concat(await db.Plants.Where(p => p.Id == plant).Select(p => p.PantryNote).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    /// <summary>The same harvest, sent before: a button pressed twice, or a page sent again. Anything else under its id is refused rather than lost.</summary>
    private async Task<HarvestEntity?> BeforeAsync(HarvestEntity now, CancellationToken ct)
    {
        if (await db.Harvests.AsNoTracking().FirstOrDefaultAsync(h => h.Id == now.Id, ct) is not { } before) return null;
        if ((before.PlantId, before.PlantingId, before.TreeId, before.PickedOn, before.Amount, before.Unit, before.Note, before.PickedBy) != (now.PlantId, now.PlantingId, now.TreeId, now.PickedOn, now.Amount, now.Unit, now.Note, now.PickedBy))
        {
            Problems.Throw("id", "That one's already saved. Save again to record this as well.");
        }

        return before;
    }

    private IQueryable<HarvestEntity> Whole() => db.Harvests.AsNoTracking().Include(h => h.Plant).Include(h => h.Planting!.Bed).Include(h => h.Tree);

    private async Task<Harvest> AgainAsync(Guid id, ServerCallContext context)
    {
        var harvest = await Whole().FirstOrDefaultAsync(h => h.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Harvest");
        return ToContract(harvest, await gardeners.EveryoneAsync(context.CancellationToken), MayDelete(harvest, await gardeners.WhoAsync(context.User(), context.CancellationToken), context.User()), await AreaNames.ReadAsync(db, context.CancellationToken), await sprayings.NowAsync(context.CancellationToken, harvest.PickedOn));
    }

    /// <summary>Your own, or anyone's for whoever looks after the garden.</summary>
    private static bool MayDelete(HarvestEntity h, Guid? who, System.Security.Claims.ClaimsPrincipal user) => user.May(PotagerPolicies.Plan) || (user.May(PotagerPolicies.Harvests) && who is not null && h.PickedBy == who);

    private Harvest ToContract(HarvestEntity h, HomePeople everyone, bool mayDelete, AreaNames areas, SpraysNow sprayed)
    {
        var held = sprayed.Picked(h);
        var may = held is null && HarvestRules.ForPantry(h.PickedOn, clock.Today, PantryDays, IsWaiting(h)) && !sprayed.Withheld(h);
        return new()
        {
            Id = h.Id.ToString(), PlantId = h.PlantId.ToString(), PlantName = h.Plant.Name, PlantingId = h.PlantingId?.ToString() ?? "", TreeId = h.TreeId?.ToString() ?? "", BedName = (h.Planting?.Bed ?? h.Tree)?.Name ?? "", AreaName = areas.Of(h.Planting?.Bed ?? h.Tree), PickedOn = h.PickedOn.Day(),
            Amount = (double)h.Amount, Unit = (HarvestUnit)h.Unit, Note = h.Note, PickedBy = everyone.Find(h.PickedBy)?.Name ?? "", MayDelete = mayDelete, InPantry = h.InPantryAt is not null, PantryWaiting = may && h.PantryWanted && h.InPantryAt is null, ForPantry = may,
            SprayWarning = held ?? "",
        };
    }
}
