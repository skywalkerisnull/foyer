using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class PlantGrpcService(PotagerDbContext db, GardenClock clock, GardenConditions conditions, IFeatures features) : PlantService.PlantServiceBase
{
    /// <summary>How many are said to suit a bed.</summary>
    private const int Suggested = 3;
    private const int LongestNote = 500, LongestSource = 400;

    public override async Task<ListPlantsResponse> ListPlants(ListPlantsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (plants, months) = (await db.Plants.AsNoTracking().OrderBy(p => p.NameKey).ToListAsync(ct), await MonthsAsync(await conditions.NowAsync(ct), ct));
        return new() { Plants = { plants.Select(p => ToContract(p, months)) } };
    }

    public override async Task<GetPlantingGuideResponse> GetPlantingGuide(GetPlantingGuideRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today, context.CancellationToken);
        var season = await conditions.NowAsync(ct);
        var months = await MonthsAsync(season, ct);
        var plants = await db.Plants.AsNoTracking().OrderByDescending(p => p.Chosen).ThenBy(p => p.NameKey).Select(p => new
        {
            Plant = p, Last = db.Plantings.Where(x => x.PlantId == p.Id).Max(x => (DateOnly?)x.StartedOn),
            Ticked = db.JobTicks.Where(t => t.Kind == (short)JobSort.Sow && t.About == p.Id).Max(t => (DateOnly?)t.DoneOn),
        }).ToListAsync(ct);
        var asked = request.BedId.Length == 0 ? (Guid?)null : Rpc.Id(request.BedId, "Bed");
        var everything = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.BedId != null).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.BedId!.Value);
        var beds = await db.Beds.AsNoTracking().Where(b => asked == null ? b.Kind != (short)BedKind.Tree : b.Id == asked).OrderBy(b => b.NameKey).ToListAsync(ct);
        if (asked is not null && beds.Count == 0) throw Rpc.NotFound("Bed");
        var free = asked is null ? beds : await db.Beds.AsNoTracking().Where(b => b.Kind != (short)BedKind.Tree).OrderBy(b => b.NameKey).ToListAsync(ct);
        free = [.. free.Where(b => everything[b.Id].All(p => p.FinishedOn is not null))];
        var areas = await AreaNames.ReadAsync(db, ct);
        var response = new GetPlantingGuideResponse { Month = new DateOnly(today.Year, today.Month, 1).Day(), FreeBeds = { free.Select(b => BedGrpcService.ToContract(b, [], today, areas)) }, Climate = PlantMonths.Name(season.Climate), Says = string.Join(' ', new[] { season.Says, Whose(plants.Select(p => p.Plant), months) }.Where(t => t.Length > 0)) };
        if (season.Home is { } home) (response.Credit, response.CreditUrl) = (home.Credit, home.CreditUrl);
        response.Free.AddRange(beds.SelectMany(b => BedPlots.Free(b, everything[b.Id].Where(p => p.FinishedOn is null), areas, request is { HasXCm: true, HasYCm: true } ? (request.XCm, request.YCm) : null)));
        var space = asked is null ? null : response.Free.FirstOrDefault()?.Patch;
        var seed = (!features.On(Switches.Seeds) ? [] : await db.SeedPackets.AsNoTracking().Include(p => p.Plant).Where(p => p.AmountLeft != (short)SeedLeft.None).OrderBy(p => p.Variety).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.PlantId);
        foreach (var p in plants.OrderByDescending(p => seed[p.Plant.Id].Any(s => SeedGrpcService.AgeOf(s, season) != Freshness.Old)))
        {
            if (SowingWindow.Of(p.Plant.SowFrom, p.Plant.SowTo) is not { } window || season.For(p.Plant) is not { } advised) continue;
            var open = window.Around(today);
            var again = advised.Advice is Advice.Now or Advice.NowUnderCover ? Succession.Due(window, p.Plant.SowEveryDays, p.Last, p.Ticked, today) : null;
            var now = new PlantNow
            {
                Plant = ToContract(p.Plant, months), Until = (open?.Last).Day(), LastWeeks = window.IsLastWeeks(today, season.LastWeeks), Started = open is { } o && p.Last >= o.First, Packets = { seed[p.Plant.Id].Select(s => SeedGrpcService.ToContract(s, season)) }, Fits = space is null ? 0 : Fits(p.Plant, beds[0], space),
                Advice = advised.Advice, Why = again is { } due ? Succession.Says(due.Ago) : advised.Why, OpensOn = advised.OpensOn.Day(), SowAgain = again is not null,
            };
            response.Advice.Add(now);
            if (window.Has(today.Month)) response.Plants.Add(now);
        }

        // Those to start, then soon, then to wait for; within each, as they were.
        PlantNow[] ordered = [.. response.Advice.OrderBy(p => p.Advice switch { Advice.Now => 0, Advice.NowUnderCover => 1, Advice.Soon => 2, _ => 3 })];
        response.Advice.Clear();
        response.Advice.AddRange(ordered);
        PlantEntity[] ready = [.. from now in ordered where now.Advice == Advice.Now && (!now.Started || now.SowAgain) join p in plants on now.Plant.Id equals p.Plant.Id.ToString() select p.Plant];
        // Those with something to climb that has nothing on it yet.
        var climbable = await db.Supports.Where(s => s.BedId != null && !db.Plantings.Any(p => p.SupportId == s.Id && p.FinishedOn == null)).Select(s => s.BedId!.Value).ToHashSetAsync(ct);
        foreach (var bed in beds.Where(b => b.WidthCm is null ? free.Any(f => f.Id == b.Id) : response.Free.Any(f => f.BedId == b.Id.ToString())))
        {
            var room = response.Free.FirstOrDefault(f => f.BedId == bed.Id.ToString())?.Patch;
            Plot? plot = room is null ? null : new Plot(room.XCm, room.YCm, room.WidthCm, room.LengthCm);
            Grown[] before = Rotation.In((BedKind)bed.Kind) ? [.. BedPlots.Grown(everything[bed.Id])] : [];
            var suits = ready.Where(p => (room is null || p.SpacingFromCm is not { } apart || apart <= Math.Min(room.WidthCm, room.LengthCm)) && Rotation.Before((Family)p.Family, today, plot, before, season.Rest) is null).Take(Suggested).ToList();
            if (suits.Count > 0) response.Suits.Add(new BedSuits { BedId = bed.Id.ToString(), PlantNames = { suits.Select(p => p.Name) }, NeedSupport = { suits.Where(p => p.Climbs == true && !climbable.Contains(bed.Id)).Select(p => p.Name) } });
        }

        response.MonthsToChange = plants.Count(p => Changes(p.Plant, months) is { Own: false });
        var known = await FiguresAsync(ct);
        response.FiguresToChange = plants.Count(p => Instead(p.Plant, known) is not null);
        return response;
    }

    private static int Fits(PlantEntity plant, BedEntity bed, Patch space) => Fit.Count(space.WidthCm, space.LengthCm, bed.Round(), rows: false, plant.SpacingFromCm, null) ?? 0;

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<ListClimateMonthsResponse> ListClimateMonths(ListClimateMonthsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var months = await MonthsAsync(await conditions.NowAsync(ct), ct);
        var plants = await db.Plants.AsNoTracking().OrderBy(p => p.NameKey).ToListAsync(ct);
        var found = from p in plants
                    let to = Changes(p, months)
                    where to is not null
                    select new ClimateMonths { PlantId = p.Id.ToString(), PlantName = p.Name, SowFrom = p.SowFrom ?? 0, SowTo = p.SowTo ?? 0, NewFrom = to.Months.Window.From, NewTo = to.Months.Window.To, Source = to.Months.Source, Own = to.Own };
        return new() { Climate = PlantMonths.Name(months.Home), Plants = { found }, Says = Whose(plants, months) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UseClimateMonthsResponse> UseClimateMonths(UseClimateMonthsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid[] ids = [.. request.PlantIds.Select(id => Rpc.Id(id, "Plant")).Distinct()];
        if (ids.Length == 0) Problems.Throw("plant_ids", "Choose at least one.");
        var months = await MonthsAsync(await conditions.NowAsync(ct), ct);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var plants = await HeldAsync(ids, ct);
        // One that has them already is as asked.
        foreach (var plant in plants)
        {
            if (Changes(plant, months)?.Months is not { } to) continue;
            Use(plant, to, months, clock.Now);
        }

        var changed = plants.Where(p => db.Entry(p).State == EntityState.Modified).ToList();
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        return new() { Plants = { changed.Select(p => ToContract(p, months)) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<ListFiguresResponse> ListFigures(ListFiguresRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (known, months) = (await FiguresAsync(ct), await MonthsAsync(await conditions.NowAsync(ct), ct));
        var found = from p in await db.Plants.AsNoTracking().Where(p => p.OldDays || p.OldSpacing).OrderBy(p => p.NameKey).ToListAsync(ct)
                    let to = Instead(p, known)
                    where to is not null
                    let days = to.Value.Days ?? default
                    let apart = to.Value.Apart ?? default
                    select new Figures
                    {
                        Plant = ToContract(p, months), Source = known[p.Key!].Source, Days = to.Value.Days is not null, NewDaysFrom = days.From ?? 0, NewDaysTo = days.To ?? 0,
                        Spacing = to.Value.Apart is not null, NewSpacingFromCm = apart.From ?? 0, NewSpacingToCm = apart.To ?? 0,
                    };
        return new() { Plants = { found } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UseFiguresResponse> UseFigures(UseFiguresRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid[] ids = [.. request.PlantIds.Select(id => Rpc.Id(id, "Plant")).Distinct()];
        if (ids.Length == 0) Problems.Throw("plant_ids", "Choose at least one.");
        var known = await FiguresAsync(ct);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var plants = await HeldAsync(ids, ct);
        List<PlantEntity> changed = [];
        foreach (var plant in plants)
        {
            if (Instead(plant, known) is not { } to) continue;
            if (to.Days is { } days) (plant.DaysFrom, plant.DaysTo) = ((short?)days.From, (short?)days.To);
            if (to.Apart is { } apart) (plant.SpacingFromCm, plant.SpacingToCm) = ((short?)apart.From, (short?)apart.To);
            (plant.OldDays, plant.OldSpacing) = (false, false);
            (plant.Source, plant.UpdatedAt) = (PlantFigures.Source(plant.Source, known[plant.Key!].Source, plant is { MonthsFor: not null, SowFrom: not null }, LongestSource), MapPlaces.After(plant.UpdatedAt, clock.Now));
            changed.Add(plant);
        }

        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        var months = await MonthsAsync(await conditions.NowAsync(ct), ct);
        return new() { Plants = { changed.Select(p => ToContract(p, months)) } };
    }

    /// <summary>By name, and held until they're saved, so nothing typed meanwhile is written over.</summary>
    private async Task<List<PlantEntity>> HeldAsync(Guid[] ids, CancellationToken ct)
    {
        var plants = await db.Plants.Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id).ForUpdate().ToListAsync(ct);
        return plants.Count < ids.Length ? throw Rpc.NotFound("Plant") : [.. plants.OrderBy(p => p.NameKey, StringComparer.Ordinal)];
    }

    private async Task<Dictionary<string, FiguresOf>> FiguresAsync(CancellationToken ct) =>
        await db.PlantFigures.AsNoTracking().ToDictionaryAsync(f => f.PlantKey, f => new FiguresOf(new(f.DaysFrom, f.DaysTo), new(f.SpacingFromCm, f.SpacingToCm), f.Source), ct);

    private static (Span? Days, Span? Apart)? Instead(PlantEntity p, Dictionary<string, FiguresOf> known) =>
        p.Key is null ? null : PlantFigures.Instead(new(p.DaysFrom, p.DaysTo), p.OldDays, new(p.SpacingFromCm, p.SpacingToCm), p.OldSpacing, known.GetValueOrDefault(p.Key));

    internal sealed record Change(MonthsFor Months, bool Own);

    /// <summary>What the home's climate would make of its months; null when they're right, or nobody has read any for there.</summary>
    internal static Change? Changes(PlantEntity p, Known months)
    {
        // Nobody has read any for there.
        if (p.Key is null || months.North) return null;
        var window = SowingWindow.Of(p.SowFrom, p.SowTo);
        return PlantMonths.Instead(window, months.Of[p.Key], months.Home) is { } to ? new(to, p.MonthsFor is null) : null;
    }

    internal static void Use(PlantEntity plant, MonthsFor to, Known months, DateTimeOffset now)
    {
        (plant.SowFrom, plant.SowTo, plant.MonthsFor) = ((short)to.Window.From, (short)to.Window.To, (short)to.Climate);
        (plant.Source, plant.Note, plant.UpdatedAt) = (PlantMonths.Source(plant.Source, to, LongestSource), PlantMonths.Note(plant.Note, months.Of[plant.Key!], to, LongestNote), MapPlaces.After(plant.UpdatedAt, now));
    }

    /// <param name="North">Of the equator: every month here is the other half of the year there.</param>
    internal sealed record Known(ILookup<string, MonthsFor> Of, Climate Home, bool North);

    /// <summary>Whose the months are, when they aren't for where home is and there are none to change them to.</summary>
    private static string Whose(IEnumerable<PlantEntity> plants, Known months)
    {
        Climate[] theirs = [.. plants.Where(p => p.SowFrom is not null).Select(p => p.MonthsFor).OfType<short>().Select(c => (Climate)c)];
        return months.North && theirs.Length > 0 ? "The months our plants came with are for south of the equator: put in your own." : PlantMonths.NoneYet(months.Home, months.Of.SelectMany(m => m), theirs);
    }

    private Task<Known> MonthsAsync(Conditions now, CancellationToken ct) => MonthsAsync(db, now.Climate, now.Home is { Latitude: > 0 }, ct);

    internal static async Task<Known> MonthsAsync(PotagerDbContext db, Climate home, bool north, CancellationToken ct) =>
        new((await db.PlantMonths.AsNoTracking().ToListAsync(ct)).ToLookup(m => m.PlantKey, m => new MonthsFor((Climate)m.Climate, new(m.SowFrom, m.SowTo), m.Source, m.Note)), home, north);

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreatePlantResponse> CreatePlant(CreatePlantRequest request, ServerCallContext context)
    {
        var plant = new PlantEntity { Id = Guid.CreateVersion7() };
        await SaveAsync(plant, request.Plant, context.CancellationToken, add: true);
        return new() { Plant = ToContract(plant, await MonthsAsync(await conditions.NowAsync(context.CancellationToken), context.CancellationToken)) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdatePlantResponse> UpdatePlant(UpdatePlantRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Plant?.Id ?? "", "Plant");
        await using var held = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var plant = (await HeldAsync([id], context.CancellationToken))[0];
        if (request.Plant!.Revision is { Length: > 0 } read && read != Revisions.Of(plant.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        await SaveAsync(plant, request.Plant, context.CancellationToken);
        await held.CommitAsync(context.CancellationToken);
        return new() { Plant = ToContract(plant, await MonthsAsync(await conditions.NowAsync(context.CancellationToken), context.CancellationToken)) };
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
            Problems.Throw("id", Switches.InUse(features));
        }

        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        return new();
    }

    private async Task SaveAsync(PlantEntity plant, Plant? said, CancellationToken ct, bool add = false)
    {
        said ??= new();
        var (months, days, apart) = ((plant.SowFrom, plant.SowTo), (plant.DaysFrom, plant.DaysTo), (plant.SpacingFromCm, plant.SpacingToCm));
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
        problems.Check(Enum.IsDefined(said.Frost), "frost", "Choose what frost does to it.");
        plant.Frost = (short)said.Frost;
        plant.SowEveryDays = problems.Number(said.SowEveryDays, "sow_every_days", 365);
        plant.MinSoilC = problems.Number(said.MinSoilC, "min_soil_c", 40);
        // Said nothing of, as by a page opened before there were any, they're as they were.
        if (said.HasClimbs) plant.Climbs = said.Climbs;
        if (said.HasHeightCm) plant.HeightCm = problems.Number(said.HeightCm, "height_cm", 2000);
        plant.Note = problems.Text(said.Note, "note", LongestNote);
        plant.Source = problems.Text(said.Source, "source", LongestSource);
        problems.Throw();
        if (months != (plant.SowFrom, plant.SowTo)) plant.MonthsFor = null;
        plant.OldDays &= days == (plant.DaysFrom, plant.DaysTo);
        plant.OldSpacing &= apart == (plant.SpacingFromCm, plant.SpacingToCm);
        plant.UpdatedAt = MapPlaces.After(plant.UpdatedAt, clock.Now);
        if (add) db.Plants.Add(plant);
        await db.SaveNamedAsync("Plant", plant.Name, ct);
    }

    private Plant ToContract(PlantEntity p, Known months)
    {
        var window = SowingWindow.Of(p.SowFrom, p.SowTo);
        var whose = p.Key is null ? null : PlantMonths.Of(window, (Climate?)p.MonthsFor, months.Of[p.Key], months.Home);
        var plant = new Plant
        {
            Id = p.Id.ToString(), Name = p.Name, Chosen = p.Chosen, Start = (Start)p.Start, SowFrom = p.SowFrom ?? 0, SowTo = p.SowTo ?? 0, DaysFrom = p.DaysFrom ?? 0, DaysTo = p.DaysTo ?? 0,
            SpacingFromCm = p.SpacingFromCm ?? 0, SpacingToCm = p.SpacingToCm ?? 0, Note = p.Note, Source = p.Source, SeedKeepsYears = p.SeedKeepsYears ?? 0, Family = (Family)p.Family,
            Frost = (Frost)p.Frost, SowEveryDays = p.SowEveryDays ?? 0, MinSoilC = p.MinSoilC ?? 0, HeightCm = p.HeightCm ?? 0, Revision = Revisions.Of(p.UpdatedAt),
            MonthsFor = window is null ? "" : PlantMonths.Name(whose), MonthsSays = PlantMonths.Unchecked(window, whose, months.Of[p.Key ?? ""]),
        };
        if (p.Climbs is { } climbs) plant.Climbs = climbs;
        return plant;
    }
}
