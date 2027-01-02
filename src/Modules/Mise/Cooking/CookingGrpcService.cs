using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Plans;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Cooking;

/// <summary>Hand-written handlers behind the generated <c>CookingService</c> base.</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class CookingGrpcService(MiseDbContext db, TimeProvider clock, ISettings settings, IZones zones, MealServings servings, MealCooking mealCooking) : CookingService.CookingServiceBase
{
    public override async Task<ListRoastProfilesResponse> ListRoastProfiles(ListRoastProfilesRequest request, ServerCallContext context)
    {
        var profiles = await db.RoastProfiles.AsNoTracking().Include(p => p.Timings).OrderBy(p => p.Name).ToListAsync(context.CancellationToken);
        var response = new ListRoastProfilesResponse();
        response.Profiles.AddRange(profiles.Select(ToContract));
        return response;
    }

    public override async Task<GetRoastProfileResponse> GetRoastProfile(GetRoastProfileRequest request, ServerCallContext context) =>
        new() { Profile = ToContract(await LoadAsync(request.Id, tracking: false, context.CancellationToken)) };

    [Authorize(Policy = MisePolicies.Kitchen)]
    public override async Task<CreateRoastProfileResponse> CreateRoastProfile(CreateRoastProfileRequest request, ServerCallContext context)
    {
        var input = request.Profile ?? throw RpcErrors.Invalid("profile", "A profile is required.");
        Validate(input);
        var entity = new RoastProfileEntity { Id = Guid.CreateVersion7(), Name = "" };
        Apply(entity, input);
        db.RoastProfiles.Add(entity);
        await db.SaveChangesAsync(context.CancellationToken);
        return new CreateRoastProfileResponse { Profile = ToContract(entity) };
    }

    [Authorize(Policy = MisePolicies.Kitchen)]
    public override async Task<UpdateRoastProfileResponse> UpdateRoastProfile(UpdateRoastProfileRequest request, ServerCallContext context)
    {
        var input = request.Profile ?? throw RpcErrors.Invalid("profile", "A profile is required.");
        Validate(input);
        var entity = await LoadAsync(input.Id, tracking: true, context.CancellationToken);
        db.RemoveRange(entity.Timings);
        await db.SaveChangesAsync(context.CancellationToken);
        Apply(entity, input);
        await db.SaveChangesAsync(context.CancellationToken);
        return new UpdateRoastProfileResponse { Profile = ToContract(entity) };
    }

    [Authorize(Policy = MisePolicies.Kitchen)]
    public override async Task<DeleteRoastProfileResponse> DeleteRoastProfile(DeleteRoastProfileRequest request, ServerCallContext context)
    {
        var id = Guid.TryParse(request.Id, out var guid) ? guid : throw RpcErrors.NotFound("Roasting profile");
        if (await db.RoastProfiles.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw RpcErrors.NotFound("Roasting profile");
        return new DeleteRoastProfileResponse();
    }

    public override async Task<PlanRoastResponse> PlanRoast(PlanRoastRequest request, ServerCallContext context)
    {
        var profile = ToContract(await LoadAsync(request.Id, tracking: false, context.CancellationToken));
        var errors = new Dictionary<string, string>();
        if (request.WeightGrams is < 100 or > 15000) errors["weight_grams"] = "Weigh the joint: between 0.1 and 15 kg.";
        if (CookPlanner.DonenessError(profile, request.Doneness) is { } doneness) errors["doneness"] = doneness;

        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        var serve = request.ServeTime is null ? (DateTimeOffset?)null : request.ServeTime.ToDateTimeOffset();
        var liked = await RoastsLiked.ForAsync(db, settings, null, context.GetHttpContext(), context.CancellationToken);
        return new PlanRoastResponse { Plan = RoastCalculator.Plan(profile, request.WeightGrams, RoastCalculator.DonenessOr(profile, request.Doneness, liked), serve, HeatingUp.Of(settings)) };
    }

    [OnlyReads("Works it out, and keeps nothing.")]
    public override async Task<GetCookPlanResponse> GetCookPlan(GetCookPlanRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var recipeId = Guid.TryParse(request.RecipeId, out var g) ? g : throw RpcErrors.NotFound("Recipe");
        var (recipe, profile) = await CookPlanSource.LoadAsync(db, recipeId, ct) ?? throw RpcErrors.NotFound("Recipe");

        var entryId = Guid.Empty;
        if (request.MealEntryId.Length > 0 && !Guid.TryParse(request.MealEntryId, out entryId)) throw RpcErrors.NotFound("Meal");
        // Picks given win; else the meal's; else the recipe's defaults.
        var meal = entryId == Guid.Empty ? null : await db.MealEntries.AsNoTracking().Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines).Include(m => m.FreezerBatch).AsSplitQuery().FirstOrDefaultAsync(m => m.Id == entryId, ct);
        // Cooked ahead, all its cooking is done on the day chosen.
        var ahead = meal?.CookAheadOn is not null;
        if (ahead) recipe = CookedAhead.Of(recipe);
        // For a meal that's only a name, the dish it's cooked from.
        var dish = meal?.Kind == (short)Contracts.Plans.V1.MealKind.Note && await CookPlanSource.OwnAsync(db, mealCooking, meal, ct) is { } first && first.RecipeId == recipeId ? first : null;
        var entry = dish ?? (meal?.RecipeId == recipeId ? meal : null);
        var picks = request.Picks ?? (dish is not null ? IngredientPicking.Load(dish.Picks) : request.MealEntryId.Length > 0 ? await CookPlanSource.EntryPicksAsync(db, entryId, ct) : null);
        var liked = await RoastsLiked.ForAsync(db, settings, entryId == Guid.Empty ? null : entryId, context.GetHttpContext(), ct);
        var (grams, doneness) = CookPlanSource.RoastOr(request.WeightGrams, request.Doneness, entry, recipe, profile, liked);
        var input = new CookPlanInput(recipe, profile, request.Servings, grams, doneness,
            request.ServeTime?.ToDateTimeOffset(), request.StartTime?.ToDateTimeOffset(), clock.GetUtcNow(), picks) { Heats = HeatingUp.Of(settings), Inches = settings.Inches() };
        if (dish is not null && request.Servings is > 0 and <= 100) input = input with { Servings = await CookPlanSource.DishServingsAsync(servings, dish, request.DishServings is > 0 and <= 100 ? request.DishServings : request.Servings, ct) };
        // Cooked alone it's only the recipe; a pizza meal's is still its pizzas.
        if (meal is not null && (meal.PizzaMm is not null || !request.OnlyThisRecipe) && (entry is not null || MealCooking.RecipeToCook(meal) == recipeId))
            input = PizzaCook.Of(input, MealToCook.Of(meal, meal.Lines.Count > 0 && request.DishServings is > 0 and <= 100 ? await CookPlanSource.LinesForAsync(servings, meal, recipe, request.DishServings, ct) : request.Servings));
        input = input with { Days = MealParts.Days(settings, zones.Home, await CookOverDays.CookAsync(db, entryId == Guid.Empty ? null : entryId, PersonDirectory.SubjectOf(context.GetHttpContext().User), ct)) };
        var errors = CookPlanner.Validate(input);
        if (CookPlanSource.DishPicksProblem(request.DishPicks) is { } dishPicksProblem) errors["dish_picks"] = dishPicksProblem;
        var (extra, extraProblem) = await CookPlanSource.ExtraDishesAsync(db, recipeId, request.ExtraDishes, liked, ct);
        if (extraProblem is not null) errors["extra_dishes"] = extraProblem;
        if (request.DishServings is < 0 or > 100) errors["dish_servings"] = "Servings must be between 1 and 100.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        var (dishes, leftOut) = request.MealEntryId.Length == 0 || request.OnlyThisRecipe ? ([], []) : await CookPlanSource.DishesAsync(db, servings, entryId, liked, ct, request.DishPicks, dish?.Id);
        if (ahead) dishes = [.. dishes.Select(d => d with { Recipe = CookedAhead.Of(d.Recipe) })];
        var each = request.DishServings > 0 ? request.DishServings : request.Servings > 0 ? request.Servings : recipe.Servings;
        // What the meal has had done, and when somebody said the rest would be.
        var known = await CookOverDays.KnownAsync(db, [dish?.Id ?? entryId, .. dishes.Select(d => d.EntryId)], ct);
        List<CookPlanInput> others = [.. dishes.Concat(extra).Select(d => CookPlanSource.Input(input, d, each) with { Days = input.Days with { Known = [.. known[d.EntryId]] } })];
        input = input with { Days = input.Days with { Known = [.. known[dish?.Id ?? entryId]] } };
        if (CookOverDays.Plan(input, others, request.StartPart, input.StartTime ?? (input.ServeTime is null ? input.Now : null)) is not var (plan, _)) throw RpcErrors.Invalid("start_part", "It hasn't that many parts.");
        plan.LeftOut.AddRange(leftOut);
        if (await EggParts.LeftoverAsync(db, plan.Ingredients, [recipeId, .. others.Select(o => Guid.Parse(o.Recipe.Id))], ct) is { } eggs) plan.Leftovers.Add(eggs);
        return new GetCookPlanResponse { Plan = plan };
    }

    private async Task<RoastProfileEntity> LoadAsync(string id, bool tracking, CancellationToken ct)
    {
        var guid = Guid.TryParse(id, out var g) ? g : throw RpcErrors.NotFound("Roasting profile");
        var query = db.RoastProfiles.Include(p => p.Timings).Where(p => p.Id == guid);
        return await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Roasting profile");
    }

    private static void Validate(RoastProfile p)
    {
        var errors = new Dictionary<string, string>();
        if (p.Name.Trim().Length is 0 or > 200) errors["name"] = "Give the profile a name (up to 200 characters).";
        if (p.OvenC is < 50 or > 300) errors["oven_c"] = "Oven temperature must be between 50 and 300°C.";
        if (p.BenchMinutes is < 0 or > 120) errors["bench_minutes"] = "Bench time must be between 0 and 120 minutes: raw meat shouldn't sit out of the fridge for more than 2 hours.";
        if (p.InitialMinutes is < 0 or > 240) errors["initial_minutes"] = "The first stage must be between 0 and 240 minutes.";
        if (p.RestMinutes is < 0 or > 240) errors["rest_minutes"] = "Resting time must be between 0 and 240 minutes.";
        if (p.InitialNote.Length > 200) errors["initial_note"] = "Keep the first stage note under 200 characters.";
        if (p.Notes.Length > 4000) errors["notes"] = "Keep the notes under 4000 characters.";
        if (p.Timings.Count == 0) errors["timings"] = "Give the timing for at least one doneness.";
        else if (p.Timings.Any(t => t.Doneness is < Doneness.Rare or > Doneness.WellDone)
            || p.Timings.Select(t => t.Doneness).Distinct().Count() != p.Timings.Count)
            errors["timings"] = "Give each doneness once.";
        else if (p.Timings.Any(t => t.MinutesPerKg is <= 0 or > 600 || t.TargetCoreC is < 30 or > 100))
            errors["timings"] = "Minutes per kg must be above 0 (up to 600), and core temperatures 30–100°C.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
    }

    private void Apply(RoastProfileEntity e, RoastProfile p)
    {
        e.Name = p.Name.Trim();
        e.OvenC = p.OvenC;
        e.BenchMinutes = p.BenchMinutes;
        e.InitialMinutes = p.InitialMinutes;
        e.InitialNote = p.InitialNote.Trim();
        e.RestMinutes = p.RestMinutes;
        e.Notes = p.Notes.Trim();
        e.UpdatedAt = clock.GetUtcNow();
        e.Timings = p.Timings.OrderBy(t => t.Doneness).Select(t => new RoastTimingEntity
        {
            ProfileId = e.Id,
            Doneness = (short)t.Doneness,
            MinutesPerKg = Math.Round((decimal)t.MinutesPerKg, 2),
            TargetCoreC = t.TargetCoreC,
        }).ToList();
    }

    internal static RoastProfile ToContract(RoastProfileEntity e)
    {
        var p = new RoastProfile
        {
            Id = e.Id.ToString(),
            Name = e.Name,
            OvenC = e.OvenC,
            BenchMinutes = e.BenchMinutes,
            InitialMinutes = e.InitialMinutes,
            InitialNote = e.InitialNote,
            RestMinutes = e.RestMinutes,
            Notes = e.Notes,
            UpdateTime = Timestamp.FromDateTimeOffset(e.UpdatedAt),
        };
        p.Timings.AddRange(e.Timings.OrderBy(t => t.Doneness).Select(t => new RoastTiming
        {
            Doneness = (Doneness)t.Doneness,
            MinutesPerKg = (double)t.MinutesPerKg,
            TargetCoreC = t.TargetCoreC,
        }));
        return p;
    }
}
