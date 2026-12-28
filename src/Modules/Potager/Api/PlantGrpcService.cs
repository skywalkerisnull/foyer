using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class PlantGrpcService(PotagerDbContext db, GardenClock clock) : PlantService.PlantServiceBase
{
    public override async Task<ListPlantsResponse> ListPlants(ListPlantsRequest request, ServerCallContext context) =>
        new() { Plants = { (await db.Plants.AsNoTracking().OrderBy(p => p.NameKey).ToListAsync(context.CancellationToken)).Select(ToContract) } };

    public override async Task<GetPlantingGuideResponse> GetPlantingGuide(GetPlantingGuideRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today, context.CancellationToken);
        var plants = await db.Plants.AsNoTracking().OrderByDescending(p => p.Chosen).ThenBy(p => p.NameKey)
            .Select(p => new { Plant = p, Last = db.Plantings.Where(x => x.PlantId == p.Id).Max(x => (DateOnly?)x.StartedOn) }).ToListAsync(ct);
        var asked = request.BedId.Length == 0 ? (Guid?)null : Rpc.Id(request.BedId, "Bed");
        var free = await db.Beds.AsNoTracking().Where(b => b.Kind != (short)BedKind.Tree && !db.Plantings.Any(p => p.BedId == b.Id && p.FinishedOn == null)).OrderBy(b => b.NameKey).ToListAsync(ct);
        var response = new GetPlantingGuideResponse { Month = new DateOnly(today.Year, today.Month, 1).Day(), FreeBeds = { free.Select(b => BedGrpcService.ToContract(b, [], today)) } };
        var growing = (await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null && p.BedId != null).ToListAsync(ct)).ToLookup(p => p.BedId!.Value);
        var garden = await db.Garden.AsNoTracking().FirstOrDefaultAsync(ct);
        var beds = await db.Beds.AsNoTracking().Where(b => asked == null ? b.Kind != (short)BedKind.Tree : b.Id == asked).OrderBy(b => b.NameKey).ToListAsync(ct);
        if (asked is not null && beds.Count == 0) throw Rpc.NotFound("Bed");
        response.Free.AddRange(beds.SelectMany(b => BedPlots.Free(b, growing[b.Id], garden, request is { HasXCm: true, HasYCm: true } ? (request.XCm, request.YCm) : null)));
        var space = asked is null ? null : response.Free.FirstOrDefault()?.Area;
        int Fits(PlantEntity p) => space is null ? 0 : Fit.Count(space.WidthCm, space.LengthCm, beds[0].Round(), rows: false, p.SpacingFromCm, null) ?? 0;
        var seed = (await db.SeedPackets.AsNoTracking().Include(p => p.Plant).Where(p => p.AmountLeft != (short)SeedLeft.None).OrderBy(p => p.Variety).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.PlantId);
        foreach (var p in plants.OrderByDescending(p => seed[p.Plant.Id].Any(s => SeedGrpcService.AgeOf(s, today) != Freshness.Old)))
        {
            if (SowingWindow.Of(p.Plant.SowFrom, p.Plant.SowTo) is not { } window || !window.Has(today.Month)) continue;
            var open = window.Around(today);
            response.Plants.Add(new PlantNow { Plant = ToContract(p.Plant), Until = (open?.Last).Day(), LastWeeks = window.IsLastWeeks(today), Started = open is { } o && p.Last >= o.First, Packets = { seed[p.Plant.Id].Select(s => SeedGrpcService.ToContract(s, today)) }, Fits = Fits(p.Plant) });
        }

        return response;
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreatePlantResponse> CreatePlant(CreatePlantRequest request, ServerCallContext context)
    {
        var plant = new PlantEntity { Id = Guid.CreateVersion7() };
        await SaveAsync(plant, request.Plant, context.CancellationToken, add: true);
        return new() { Plant = ToContract(plant) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdatePlantResponse> UpdatePlant(UpdatePlantRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Plant?.Id ?? "", "Plant");
        var plant = await db.Plants.FirstOrDefaultAsync(p => p.Id == id, context.CancellationToken) ?? throw Rpc.NotFound("Plant");
        await SaveAsync(plant, request.Plant, context.CancellationToken);
        return new() { Plant = ToContract(plant) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeletePlantResponse> DeletePlant(DeletePlantRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Plant");
        try
        {
            if (await db.Plants.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Plant");
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation)
        {
            Problems.Throw("id", "It's been planted or picked, or there's seed of it, so it's part of the garden's history. Take it off your list instead.");
        }

        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        return new();
    }

    private async Task SaveAsync(PlantEntity plant, Plant? said, CancellationToken ct, bool add = false)
    {
        said ??= new();
        var problems = new Problems();
        (plant.Name, plant.NameKey) = problems.Name(said.Name, "Give it a name.");
        problems.Check(Enum.IsDefined(said.Start), "start", "Choose how it's started.");
        plant.Start = (short)said.Start;
        plant.Chosen = said.Chosen;
        plant.SowFrom = problems.Number(said.SowFrom, "sow_from", 12);
        plant.SowTo = problems.Number(said.SowTo, "sow_to", 12);
        problems.Check(plant.SowFrom is null == plant.SowTo is null, "sow_to", "Choose both months, or neither.");
        plant.DaysFrom = problems.Number(said.DaysFrom, "days_from", 3650);
        plant.DaysTo = problems.Number(said.DaysTo, "days_to", 3650);
        problems.Check(plant.DaysTo is null || plant.DaysTo >= (plant.DaysFrom ?? short.MaxValue), "days_to", "The second number can't be less than the first.");
        plant.SpacingFromCm = problems.Number(said.SpacingFromCm, "spacing_from_cm", 2000);
        plant.SpacingToCm = problems.Number(said.SpacingToCm, "spacing_to_cm", 2000);
        problems.Check(plant.SpacingToCm is null || plant.SpacingToCm >= (plant.SpacingFromCm ?? short.MaxValue), "spacing_to_cm", "The second number can't be less than the first.");
        plant.SeedKeepsYears = problems.Number(said.SeedKeepsYears, "seed_keeps_years", 50);
        problems.Check(Enum.IsDefined(said.Family), "family", "Choose its family.");
        plant.Family = (short)said.Family;
        plant.Note = problems.Text(said.Note, "note", 500);
        plant.Source = problems.Text(said.Source, "source", 200);
        problems.Throw();
        plant.UpdatedAt = clock.Now;
        if (add) db.Plants.Add(plant);
        await db.SaveNamedAsync("Plant", plant.Name, ct);
    }

    internal static Plant ToContract(PlantEntity p) => new()
    {
        Id = p.Id.ToString(), Name = p.Name, Chosen = p.Chosen, Start = (Start)p.Start, SowFrom = p.SowFrom ?? 0, SowTo = p.SowTo ?? 0, DaysFrom = p.DaysFrom ?? 0, DaysTo = p.DaysTo ?? 0,
        SpacingFromCm = p.SpacingFromCm ?? 0, SpacingToCm = p.SpacingToCm ?? 0, Note = p.Note, Source = p.Source, SeedKeepsYears = p.SeedKeepsYears ?? 0, Family = (Family)p.Family,
    };
}
