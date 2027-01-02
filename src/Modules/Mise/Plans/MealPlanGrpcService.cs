using System.Security.Claims;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Coles;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>Hand-written handlers behind the generated <c>MealPlanService</c> base.</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed partial class MealPlanGrpcService(MiseDbContext db, TimeProvider clock, IZones zones, IOptionsSnapshot<ColesOptions> coles, PersonDirectory people, MealServings servings, MealCooking cooking, ISettings settings,
    WeekRule weekRule, Notifications.Listeners listeners, MealParts parts, MealPreps preps, CookSessionStore cooks, CookSessionNotifier cookNews, IPeople foyer) : MealPlanService.MealPlanServiceBase
{
    private const short Planned = (short)MealEntryStatus.Planned;
    private const short Candidate = (short)MealEntryStatus.Candidate;
    private const short Skipped = (short)MealEntryStatus.Skipped;
    private const short RecipeKind = (short)MealKind.Recipe;
    private const short LeftoversKind = (short)MealKind.Leftovers;
    private const short FreezerKind = (short)MealKind.Freezer;
    private const int MaxEaters = 20;

    public override async Task<GetWeekResponse> GetWeek(GetWeekRequest request, ServerCallContext context)
    {
        var start = await ParseWeekAsync(request.WeekStart, context.CancellationToken);
        var end = start.AddDays(6);
        var week = new Week { WeekStart = Weeks.ToText(start) };
        week.Entries.AddRange(await ReadAsync(m => m.Date >= start && m.Date <= end, context));
        // What this week's days have to do for its own meals and for later ones.
        string first = Weeks.ToText(start), last = Weeks.ToText(end);
        week.EarlyParts.AddRange((await parts.BetweenAsync(start, end.AddDays(LongWait.DaysAhead), context.CancellationToken)).SelectMany(parts.Contract)
            .Where(p => string.CompareOrdinal(p.Date, first) >= 0 && string.CompareOrdinal(p.Date, last) <= 0).OrderBy(p => p.StartTime));
        var (ahead, clashes) = await preps.BetweenAsync(start, end, context.CancellationToken);
        week.Preps.AddRange(ahead);
        week.PrepClashes.AddRange(clashes);
        if ((await ShoppedMarks.ReadAsync(db, [start], context.CancellationToken)).GetValueOrDefault(start) is { } shopped) week.ShoppedTime = Timestamp.FromDateTimeOffset(shopped.At);
        return new GetWeekResponse { Week = week };
    }

    private async Task<List<MealEntry>> ReadAsync(System.Linq.Expressions.Expression<Func<MealEntryEntity, bool>> which, ServerCallContext context)
    {
        var me = Caller(context).Subject;
        var entries = await db.MealEntries.AsNoTracking()
            .Include(m => m.Recipe).ThenInclude(r => r!.Photos)
            .Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines)
            .Include(m => m.FreezerBatch).ThenInclude(b => b!.FinishRecipe)
            .Include(m => m.TakeawayPlace)
            .Include(m => m.LeftoversOf).ThenInclude(f => f!.Recipe).ThenInclude(r => r!.Photos)
            .Include(m => m.With).ThenInclude(w => w!.Cooks)
            .Include(m => m.Votes).ThenInclude(v => v.Person)
            .Include(m => m.Eaters)
            .Include(m => m.Cooks)
            .Where(which)
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.PlacedAt).ThenBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .AsSplitQuery()
            .ToListAsync(context.CancellationToken);

        var leftovers = await LeftoversFromAsync(entries.Where(e => e.Kind == RecipeKind || e.PizzaMm is not null).Select(e => e.Id).ToList(), context.CancellationToken);
        var eating = await servings.ResolveAsync(entries, context.CancellationToken);
        var warnings = await servings.WarningsAsync(entries, eating, context.CancellationToken);
        var liked = await LikedAsync(entries, context.CancellationToken);
        var early = await parts.ForAsync(entries, context.CancellationToken);
        var ready = await ReadyAsync(entries, context.CancellationToken);
        var cookFrom = await CookFromAsync(entries, context.CancellationToken);
        return [.. entries.Select(e => WithParts(ToContract(e, me, leftovers, eating[e.Id], warnings[e.Id], liked(e), cookFrom.GetValueOrDefault(e.Id), ready), early.GetValueOrDefault(e.Id)))];
    }

    public override async Task<ListMealEntriesResponse> ListMealEntries(ListMealEntriesRequest request, ServerCallContext context)
    {
        if (request.Id.Length > 0 == request.RecipeId.Length > 0) throw RpcErrors.Invalid("id", "Give an id or a recipe_id.");
        var id = Guid.TryParse(request.Id.Length > 0 ? request.Id : request.RecipeId, out var one) ? one : Guid.Empty;
        var entries = await (request.Id.Length > 0 ? ReadAsync(await PartsAsync(id, request.WithLeftovers, context.CancellationToken), context) : ReadAsync(m => m.RecipeId == id, context));
        return new ListMealEntriesResponse { Entries = { entries.OrderBy(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Slot).ThenBy(e => e.WithEntryId.Length > 0) } };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<CreateMealEntryResponse> CreateMealEntry(CreateMealEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var entry = request.Entry ?? throw RpcErrors.Invalid("entry", "An entry is required.");
        var errors = new Dictionary<string, string>();
        Guid? withId = null;
        if (entry.WithEntryId.Length > 0)
        {
            // A dish goes where its meal is, whatever the request says.
            var main = Guid.TryParse(entry.WithEntryId, out var mainId) ? await db.MealEntries.AsNoTracking().FirstOrDefaultAsync(m => m.Id == mainId, ct) : null;
            if (main is null) throw RpcErrors.Invalid("with_entry_id", NoSuchMeal);
            withId = main.Id;
            entry.Date = Weeks.ToText(main.Date);
            entry.Slot = (MealSlot)main.Slot;
            if (entry.Status == MealEntryStatus.Candidate) errors["status"] = "A dish is part of a planned meal, not voted on.";
            if (entry.FreezerCook) errors["freezer_cook"] = "Cook for the freezer as a meal of its own.";
        }

        if (!System.Enum.IsDefined(entry.Course)) errors["course"] = "Choose entrée, main, sauce, side or dessert.";
        if (!Weeks.TryParse(entry.Date, out var date)) errors["date"] = "Give the day as YYYY-MM-DD.";
        if (!MealSlots.IsSlot(entry.Slot)) errors["slot"] = MealSlots.Choose;
        if (entry.Status is not (MealEntryStatus.Unspecified or MealEntryStatus.Planned or MealEntryStatus.Candidate)) errors["status"] = "Unknown status.";
        if (entry.Servings is < 0 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        if (entry.ExtraToFreeze is < 0 or > 100) errors["extra_to_freeze"] = "Extra to freeze must be between 0 and 100.";
        var eaterIds = await EaterIdsAsync(entry.EaterIds, errors, ct);
        if (IngredientPicking.Problem(entry.Picks) is { } picksProblem) errors["picks"] = picksProblem;
        if (entry.WeightGrams != 0 && !MealRoasts.IsWeight(entry.WeightGrams)) errors["weight_grams"] = MealRoasts.WeightProblem;
        if (!System.Enum.IsDefined(entry.Doneness)) errors["doneness"] = "Unknown doneness.";
        if (!ServeTimes.TryParse(entry.ServeTime, out var serveTime)) errors["serve_time"] = ServeTimes.Problem;
        else if (serveTime is not null && withId is not null) errors["serve_time"] = "A dish is served with its meal: set the meal's time.";

        var (kind, kindErrors) = MealKinds.Resolve(entry);
        foreach (var (field, message) in kindErrors) errors.TryAdd(field, message);
        if (entry.Picks is not null && kind != MealKind.Recipe) errors.TryAdd("picks", NotPickable);
        if (entry.WeightGrams != 0 && kind != MealKind.Recipe) errors.TryAdd("weight_grams", MealRoasts.NoWeight);
        Guid recipeId = default, batchId = default, sourceId = default, placeId = default;
        switch (kind)
        {
            case MealKind.Recipe when !Guid.TryParse(entry.RecipeId, out recipeId):
                errors["recipe_id"] = "That recipe doesn't exist.";
                break;
            case MealKind.Freezer when !Guid.TryParse(entry.FreezerBatchId, out batchId):
                errors["freezer_batch_id"] = "That freezer meal doesn't exist.";
                break;
            case MealKind.Leftovers when !Guid.TryParse(entry.LeftoversOfEntryId, out sourceId):
                errors["leftovers_of_entry_id"] = NoSuchMeal;
                break;
            case MealKind.Takeaway when !Guid.TryParse(entry.TakeawayPlaceId, out placeId):
                errors["takeaway_place_id"] = "That place doesn't exist.";
                break;
        }

        if (entry.Pizza is { } pizza)
        {
            if (kind != MealKind.Recipe) errors.TryAdd("pizza", "Pizza is planned with a dough's recipe.");
            else if (withId is not null) errors.TryAdd("pizza", "Pizza is a meal of its own, not a dish of another.");
            else if (entry.FreezerCook) errors.TryAdd("pizza", "To cook dough just for the freezer, plan its recipe by itself.");
            else if (entry.ExtraToFreeze > 0) errors.TryAdd("extra_to_freeze", "Make more pizzas instead, and plan them for a later day.");
            else if (PizzaRules.Problem(pizza) is { } pizzaProblem) errors.TryAdd("pizza", pizzaProblem);
            else if (pizza.Each.Length > 0 || pizza.Pizzas.SelectMany(p => p.Toppings).Any(MealLines.IsDish)) errors.TryAdd("pizza", "Plan that from a saved meal, with :planSaved.");
        }

        if (entry.LeftoverPizzas.Count > 0 && kind != MealKind.Leftovers) errors.TryAdd("leftover_pizzas", "Only leftovers of a pizza meal are so many pizzas.");
        if (entry.FreezerCook)
        {
            // Cooked just for the freezer: a planned recipe nobody eats, for its portions to freeze.
            if (kind != MealKind.Recipe) errors.TryAdd("freezer_cook", "Only a recipe can be cooked just for the freezer.");
            if (entry.Status == MealEntryStatus.Candidate) errors.TryAdd("status", "Cooking for the freezer is planned, not voted on.");
            if (entry.ExtraToFreeze < 1) errors.TryAdd("extra_to_freeze", "Say how many portions to freeze.");
            if (entry.EaterIds.Count > 0) errors.TryAdd("eater_ids", "Nobody eats a meal cooked just for the freezer.");
            if (entry.Servings > 0) errors.TryAdd("servings", "A meal cooked just for the freezer serves nobody: set the portions to freeze.");
        }

        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        var status = entry.Status == MealEntryStatus.Candidate ? Candidate : Planned;
        var entity = new MealEntryEntity
        {
            // The call's own number when there is one: asked again, it can say which meal it made (DoneOnce).
            Id = db.Once?.Id ?? Guid.CreateVersion7(),
            Date = date,
            Slot = (short)entry.Slot,
            Status = status,
            Kind = (short)kind,
            Note = kind == MealKind.Note ? "" : entry.Note.Trim(),
            WithEntryId = withId,
            Course = (short)entry.Course,
            ExtraToFreeze = entry.ExtraToFreeze,
            FreezerCook = entry.FreezerCook,
            ServingsOverride = entry.Servings > 0 ? entry.Servings : null,
            ServeTime = serveTime,
            Eaters = [.. eaterIds.Select(p => new MealEntryEaterEntity { PersonId = p })],
            CreatedBy = Caller(context).Subject,
            CreatedByPersonId = await MyIdAsync(context),
            CreatedAt = clock.GetUtcNow(),
            PlacedAt = clock.GetUtcNow(),
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(db, ct);
        entity.ShoppingWeek = Weeks.StartOf(date, starts);
        if (withId is { } servedWith)
        {
            // Locked so the meal can't move or go while a dish is being added to it.
            var main = await LockAsync(servedWith, ct) ?? throw RpcErrors.Invalid("with_entry_id", NoSuchMeal);
            if (main.Status != Planned) throw RpcErrors.FailedPrecondition("Dishes can only be added to a planned meal.");
            if (main.FreezerCook) throw RpcErrors.FailedPrecondition("Nobody eats a meal cooked just for the freezer, so nothing goes with it.");
            if (main.WithEntryId is not null) throw RpcErrors.Invalid("with_entry_id", "That's a dish itself: add this to the meal it goes with.");
            (entity.Date, entity.Slot, entity.ShoppingWeek) = (main.Date, main.Slot, Weeks.StartOf(main.CookedOn, starts));
            (entity.CookAheadOn, entity.CookAheadAt) = (main.CookAheadOn, main.CookAheadAt);
        }

        FreezerBatchEntity? fromFreezer = null;
        MealPizza? ofPizza = null;
        if (kind == MealKind.Freezer)
        {
            var batch = await db.FreezerBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId, ct)
                ?? throw RpcErrors.Invalid("freezer_batch_id", "That freezer meal doesn't exist.");
            entity.FreezerBatchId = batch.Id;
            entity.Title = batch.Name;
            if (batch.Portions == 0 || entity.ServingsOverride > batch.Portions) throw ShortOf(batch);
            fromFreezer = batch;
        }
        else if (kind == MealKind.Leftovers)
        {
            // Locked so the meal can't be removed while its leftovers are being added.
            var source = await LockAsync(sourceId, ct) ?? throw RpcErrors.Invalid("leftovers_of_entry_id", NoSuchMeal);
            if (LeftoversRules.CheckSource(LeftoversRules.KindOf(source), (MealEntryStatus)source.Status, source.CookedOn, date, settings.Get(MiseSettings.LeftoversLatest)) is { } problem)
            {
                throw RpcErrors.Invalid("leftovers_of_entry_id", problem);
            }

            var sourceTitle = source.RecipeId is { } id
                && source.PizzaMm is null ? await db.Recipes.Where(r => r.Id == id).Select(r => r.Title).FirstOrDefaultAsync(ct) ?? source.Title
                : source.Title;
            if (source.PizzaMm is not null)
            {
                if (PizzaRules.LeftoversProblem(entry.LeftoverPizzas, ofPizza = await PizzasLeftAsync(source.Id, ct)) is { } none) throw RpcErrors.Invalid("leftover_pizzas", none);
                if (entry.LeftoverPizzas.Count == 0 && entry.Servings > ofPizza.Spare) throw RpcErrors.Invalid("servings", $"Only {PizzaRules.Pizzas(ofPizza.Spare, ofPizza.Each)} left over.");
            }
            else if (entry.LeftoverPizzas.Count > 0) throw RpcErrors.Invalid("leftover_pizzas", "That meal isn't pizza.");

            (entity.LeftoversOfEntryId, entity.Each) = (source.Id, source.Each);
            entity.Title = LeftoversRules.Title(sourceTitle);
        }
        else if (kind == MealKind.Takeaway)
        {
            var place = await db.TakeawayPlaces.AsNoTracking().FirstOrDefaultAsync(p => p.Id == placeId, ct)
                ?? throw RpcErrors.Invalid("takeaway_place_id", "That place doesn't exist.");
            entity.TakeawayPlaceId = place.Id;
            entity.Title = place.Name;
        }
        else if (kind == MealKind.Note)
        {
            entity.Title = entry.Note.Trim();
        }
        else
        {
            var recipe = await db.Recipes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recipeId, ct)
                ?? throw RpcErrors.Invalid("recipe_id", "That recipe doesn't exist.");
            entity.RecipeId = recipe.Id;
            entity.Recipe = null;
            entity.Title = recipe.Title;
            entity.Picks = IngredientPicking.Store(entry.Picks);
            if (entry.Pizza is not null)
            {
                if (recipe.Bases == 0) throw RpcErrors.Invalid("recipe_id", PizzaRules.NotADough);
                entity.Title = PizzaRules.Title;
                SetPizzas(entity, entry.Pizza);
            }

            if (entry.WeightGrams != 0)
            {
                await CheckRoastAsync(entity, entry.WeightGrams, entry.Doneness, ct);
                (entity.WeightGrams, entity.Doneness) = (entry.WeightGrams, (short)entry.Doneness);
            }
            if (entity.Course == 0) entity.Course = recipe.Course;
            else if (recipe.Course == 0)
            {
                // Said once, it's remembered.
                await db.Recipes.Where(r => r.Id == recipe.Id && r.Course == 0).ExecuteUpdateAsync(u => u.SetProperty(r => r.Course, entity.Course), ct);
            }
        }

        if (withId is not null && entity.Course == 0) entity.Course = (short)Contracts.Recipes.V1.Course.Side;

        db.MealEntries.Add(entity);
        await db.SaveChangesAsync(ct);
        if (fromFreezer is not null && status == Planned)
        {
            // Saved first, so who's eating sees it in its slot. Typed servings were checked above; otherwise
            // it takes what who's eating needs, as far as the batch goes.
            var target = await TargetAsync(entity, ct);
            entity.PortionsTaken = Math.Min(target, fromFreezer.Portions);
            await TakeFromFreezerAsync(fromFreezer.Id, entity.PortionsTaken, ct, fromFreezer.Name);
            await db.SaveChangesAsync(ct);
        }

        if (ofPizza is not null)
        {
            // Saved first, as a freezer meal is, so who's eating is known. Nobody said how many: what they need, as far as it goes.
            var size = ofPizza.SizeMm;
            IEnumerable<LeftoverPizza> had = entry.LeftoverPizzas.Count > 0 ? entry.LeftoverPizzas
                : [new LeftoverPizza { Count = entry.Servings > 0 ? entry.Servings : Math.Max(1, PizzaAmounts.Tonight((await servings.ResolveAsync([entity], ct))[entity.Id].Servings, ofPizza.Spare, size, settings.Get(MiseSettings.PizzaSize))) }];
            foreach (var (some, n) in had.Select((h, n) => (h, n)))
            {
                var row = PizzaRules.ToEntity(some.Name, some.Count, [], size, size, n, clock.GetUtcNow());
                row.EntryId = entity.Id;
                db.Pizzas.Add(row);
            }

            await db.SaveChangesAsync(ct);
        }

        // Named eaters leave the other meals in the slot; a freezer meal there gives back what they'd have had.
        await servings.ReconcileFreezerAsync([(entity.Date, entity.Slot)], ct);
        if (status == Candidate) await NotifyAsync(Notifications.PlanActivityKind.Suggested, entity.Id, context);
        await tx.CommitAsync(ct);
        return new CreateMealEntryResponse { Entry = await ContractAsync(await LoadAsync(entity.Id, ct), Caller(context).Subject, ct) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<PlanMealAcrossDaysResponse> PlanMealAcrossDays(PlanMealAcrossDaysRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var errors = new Dictionary<string, string>();
        var isRecipe = request.RecipeId.Length > 0;
        Guid recipeId = default, batchId = default;
        if (isRecipe == request.FreezerBatchId.Length > 0) errors["recipe_id"] = "Choose one recipe or one freezer meal.";
        else if (isRecipe && !Guid.TryParse(request.RecipeId, out recipeId)) errors["recipe_id"] = "That recipe doesn't exist.";
        else if (!isRecipe && !Guid.TryParse(request.FreezerBatchId, out batchId)) errors["freezer_batch_id"] = "That freezer meal doesn't exist.";

        var days = new List<BatchDay>();
        foreach (var day in request.Days)
        {
            if (!Weeks.TryParse(day.Date, out var date)) errors["days"] = "Give each day as YYYY-MM-DD.";
            else if (!MealSlots.IsSlot(day.Slot)) errors["days"] = MealSlots.Choose;
            else days.Add(new BatchDay(date, day.Slot));
        }

        var ordered = MealBatches.Order(days);
        if (!errors.ContainsKey("days") && MealBatches.CheckDays(ordered, settings.Get(MiseSettings.MostDaysAtOnce)) is { } dayProblem) errors["days"] = dayProblem;
        if (request.Cooking is not (BatchCooking.Unspecified or BatchCooking.CookOnce or BatchCooking.EachTime)) errors["cooking"] = "Say whether to cook once or each time.";
        if (request.Servings is < 0 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        if (request.ExtraToFreeze is < 0 or > 100) errors["extra_to_freeze"] = "Extra to freeze must be between 0 and 100.";
        if (request.ExtraToFreeze > 0 && !isRecipe) errors["extra_to_freeze"] = "Only a recipe you cook can have extra to freeze.";
        var note = request.Note.Trim();
        if (note.Length > MealKinds.NoteMax) errors["note"] = "Keep the note under 200 characters.";
        if (IngredientPicking.Problem(request.Picks) is { } picksProblem) errors["picks"] = picksProblem;
        else if (request.Picks is not null && !isRecipe) errors["picks"] = NotPickable;
        DateOnly? aheadOn = null;
        var aheadAt = settings.Get(MiseSettings.EarlyStepsAt);
        if (request.CookAhead is { Date.Length: > 0 } cookAhead)
        {
            if (!isRecipe) errors["cook_ahead"] = "Only a recipe can be cooked ahead.";
            else if (request.Cooking == BatchCooking.EachTime) errors["cook_ahead"] = "Cooked each time, it's cooked on its days: cook it once to cook it ahead.";
            else if (!Weeks.TryParse(cookAhead.Date, out var on)) errors["cook_ahead"] = "Give the day as YYYY-MM-DD.";
            else if (!ServeTimes.TryParse(cookAhead.StartTime, out var at)) errors["cook_ahead"] = ServeTimes.Problem;
            else if (ordered.Count > 0 && CookAheads.Problem(on, ordered[0].Date, Weeks.Today(clock, zones), settings.Get(MiseSettings.FridgeDays)) is { } tooFar) errors["cook_ahead"] = tooFar;
            else (aheadOn, aheadAt) = (on, at ?? aheadAt);
        }

        var eaterIds = await EaterIdsAsync(request.EaterIds, errors, ct);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        var now = clock.GetUtcNow();
        var subject = Caller(context).Subject;
        var myId = await MyIdAsync(context);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(db, ct);
        MealEntryEntity New(BatchDay day, short kind, string title) => new()
        {
            Id = Guid.CreateVersion7(),
            Date = day.Date,
            Slot = (short)day.Slot,
            Status = Planned,
            ShoppingWeek = Weeks.StartOf(day.Date, starts),
            Kind = kind,
            Title = title,
            Note = note,
            ServingsOverride = request.Servings > 0 ? request.Servings : null,
            Eaters = [.. eaterIds.Select(p => new MealEntryEaterEntity { PersonId = p })],
            CreatedBy = subject,
            CreatedByPersonId = myId,
            CreatedAt = now,
            PlacedAt = now,
        };

        var entities = new List<MealEntryEntity>();
        var cooking = BatchCooking.Unspecified;
        if (isRecipe)
        {
            var recipe = await db.Recipes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recipeId, ct)
                ?? throw RpcErrors.Invalid("recipe_id", "That recipe doesn't exist.");
            var cookOnce = aheadOn is not null || request.Cooking == BatchCooking.CookOnce || (request.Cooking == BatchCooking.Unspecified && recipe.Batchable);
            cooking = cookOnce ? BatchCooking.CookOnce : BatchCooking.EachTime;
            if (cookOnce && MealBatches.CookOnceProblem(ordered, settings.Get(MiseSettings.LeftoversLatest), aheadOn) is { } problem) throw RpcErrors.Invalid("days", problem);

            MealEntryEntity? cooked = null;
            foreach (var day in MealBatches.Plan(MealKind.Recipe, cookOnce, ordered, settings.Get(MiseSettings.FridgeDays), aheadOn))
            {
                if (day.Role == BatchRole.Leftovers)
                {
                    var leftovers = New(day.Day, LeftoversKind, LeftoversRules.Title(recipe.Title));
                    leftovers.LeftoversOfEntryId = cooked!.Id;
                    entities.Add(leftovers);
                    continue;
                }

                var meal = New(day.Day, RecipeKind, recipe.Title);
                meal.RecipeId = recipe.Id;
                meal.Picks = IngredientPicking.Store(request.Picks);
                // Extra to freeze goes on the day it's cooked (the first, when cooked each time).
                meal.ExtraToFreeze = cooked is null ? request.ExtraToFreeze : 0;
                if (aheadOn is { } prepared)
                    (meal.CookAheadOn, meal.CookAheadAt, meal.ShoppingWeek) = (prepared, aheadAt, Weeks.StartOf(prepared, starts));
                cooked ??= meal;
                entities.Add(meal);
            }

            // The cooking day first, so its leftovers have it to point at.
            db.MealEntries.Add(entities[0]);
            await db.SaveChangesAsync(ct);
            db.MealEntries.AddRange(entities.Skip(1));
            await db.SaveChangesAsync(ct);
        }
        else
        {
            var batch = await db.FreezerBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId, ct)
                ?? throw RpcErrors.Invalid("freezer_batch_id", "That freezer meal doesn't exist.");
            foreach (var day in ordered)
            {
                var meal = New(day, FreezerKind, batch.Name);
                meal.FreezerBatchId = batch.Id;
                entities.Add(meal);
            }

            // Saved first, so who's eating sees each in its slot; then every day's portions come out together, or none do.
            db.MealEntries.AddRange(entities);
            await db.SaveChangesAsync(ct);
            var eating = await servings.ResolveAsync(entities, ct);
            var needed = entities.Select(e => e.ServingsOverride ?? eating[e.Id].Needed).ToList();
            var left = await db.FreezerBatches.Where(b => b.Id == batch.Id).Select(b => b.Portions).FirstAsync(ct);
            if (MealBatches.FreezerShort(batch.Name, left, needed, ordered.All(d => d.Slot == MealSlot.Dinner)) is { } shortOf)
            {
                throw RpcErrors.FailedPrecondition(shortOf);
            }

            for (var i = 0; i < entities.Count; i++) entities[i].PortionsTaken = needed[i];
            await TakeFromFreezerAsync(batch.Id, needed.Sum(), ct, batch.Name);
            await db.SaveChangesAsync(ct);
        }

        // Named eaters leave the other meals in each slot; a freezer meal there gives back what they'd have had.
        await servings.ReconcileFreezerAsync(entities.Select(e => (e.Date, e.Slot)).Distinct(), ct);
        await tx.CommitAsync(ct);

        var response = new PlanMealAcrossDaysResponse { Cooking = cooking };
        foreach (var entity in entities) response.Entries.Add(await ContractAsync(await LoadAsync(entity.Id, ct), subject, ct));
        if (cooking == BatchCooking.CookOnce)
        {
            response.CookServings = MealBatches.CookServings(response.Entries.Select(e => e.Servings), request.ExtraToFreeze);
        }

        return response;
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<PlanSavedMealResponse> PlanSavedMeal(PlanSavedMealRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var errors = new Dictionary<string, string>();
        if (!Weeks.TryParse(request.Date, out var date)) errors["date"] = "Give the day as YYYY-MM-DD.";
        if (!MealSlots.IsSlot(request.Slot)) errors["slot"] = MealSlots.Choose;
        if (request.Servings is < 0 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        if (request.ExtraToFreeze is < 0 or > 100) errors["extra_to_freeze"] = "Extra to freeze must be between 0 and 100.";
        var eaterIds = await EaterIdsAsync(request.EaterIds, errors, ct);
        var saved = Guid.TryParse(request.SavedMealId, out var savedId)
            ? await db.SavedMeals.AsNoTracking().Include(m => m.Dishes).ThenInclude(d => d.Recipe).FirstOrDefaultAsync(m => m.Id == savedId, ct) : null;
        if (saved is null) errors["saved_meal_id"] = "That saved meal doesn't exist.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        Guid? asked = null;
        if (request.EntryId.Length > 0) asked = Guid.TryParse(request.EntryId, out var own) && own != Guid.Empty ? own : throw RpcErrors.Invalid("entry_id", "That isn't an id.");
        if (await db.SavedMealParts.AnyAsync(p => p.SavedMealId == savedId, ct)) return await PlanChosenAsync(request, saved!, asked, date, eaterIds, context);
        if (request.Preview) return new PlanSavedMealResponse();
        if (request.Chosen is not null) throw RpcErrors.Invalid("chosen", $"{saved!.Name} has nothing to choose.");

        static Contracts.Recipes.V1.Course CourseOf(SavedMealDishEntity d) => (Contracts.Recipes.V1.Course)(d.Course != 0 ? d.Course : d.Recipe?.Course ?? 0);
        var dishes = SavedMealRules.MainFirst([.. saved!.Dishes.OrderBy(d => d.Position)], CourseOf);
        if (dishes.Count == 0) throw RpcErrors.FailedPrecondition($"{saved.Name} has nothing in it.");
        if (request.ExtraToFreeze > 0 && dishes[0].RecipeId is null) throw RpcErrors.Invalid("extra_to_freeze", "Only a recipe you cook can have extra to freeze.");

        var now = clock.GetUtcNow();
        var subject = Caller(context).Subject;
        var myId = await MyIdAsync(context);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await AlreadyAsync(asked, request, date, subject, ct) is { } already) return already;
        var starts = await weekRule.HoldAsync(db, ct);
        var entities = dishes.Select((d, i) => new MealEntryEntity
        {
            Id = i == 0 && asked is { } first ? first : Guid.CreateVersion7(),
            Date = date,
            Slot = (short)request.Slot,
            Status = request.AsOption ? Candidate : Planned,
            ShoppingWeek = Weeks.StartOf(date, starts),
            Kind = d.RecipeId is null ? (short)MealKind.Note : RecipeKind,
            RecipeId = d.RecipeId,
            Title = d.Recipe?.Title ?? d.Title,
            Course = CourseOf(d) is var course && course == 0 && i > 0 ? (short)Contracts.Recipes.V1.Course.Side : (short)course,
            ServingsOverride = i == 0 && request.Servings > 0 ? request.Servings : null,
            ExtraToFreeze = i == 0 ? request.ExtraToFreeze : 0,
            Eaters = i == 0 ? [.. eaterIds.Select(p => new MealEntryEaterEntity { PersonId = p })] : [],
            CreatedBy = subject,
            CreatedByPersonId = myId,
            CreatedAt = now,
            PlacedAt = now,
        }).ToList();
        foreach (var dish in entities.Skip(1)) dish.WithEntryId = entities[0].Id;

        db.MealEntries.Add(entities[0]);
        await db.SaveChangesAsync(ct);
        db.MealEntries.AddRange(entities.Skip(1));
        await db.SaveChangesAsync(ct);
        // Named eaters leave the other meals in the slot; a freezer meal there gives back what they'd have had.
        await servings.ReconcileFreezerAsync([(entities[0].Date, entities[0].Slot)], ct);
        if (request.AsOption) await NotifyAsync(Notifications.PlanActivityKind.Suggested, entities[0].Id, context);
        await tx.CommitAsync(ct);

        var response = new PlanSavedMealResponse();
        foreach (var entity in entities) response.Entries.Add(await ContractAsync(await LoadAsync(entity.Id, ct), subject, ct));
        return response;
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<DeleteMealEntryResponse> DeleteMealEntry(DeleteMealEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var entry = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var dishes = await DishesAsync(id, ct);
        var leftovers = await LeftoversToGoAsync([id, .. dishes.Select(d => d.Id)], request.WithLeftovers, ct);
        List<MealEntryEntity> going = [entry, .. dishes, .. leftovers];
        var ended = await cooks.EndRestingAsync([.. going.Select(m => m.Id)], ct);
        await RemoveAsync(going, ct);

        // Their eaters go back to the others in each slot.
        await servings.ReconcileFreezerAsync(going.Select(m => (m.Date, m.Slot)), ct);
        await listeners.TakeBackMealsAsync(going.Select(m => m.Id), ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(ended);
        return new DeleteMealEntryResponse();
    }

    public override async Task<VoteForMealEntryResponse> VoteForMealEntry(VoteForMealEntryRequest request, ServerCallContext context)
    {
        var caller = Caller(context);
        // Find (or link) the voter's person first: claiming may reset the change tracker.
        var person = await people.EnsureCallerAsync(context.GetHttpContext().User, context.CancellationToken);
        var entry = await LoadAsync(ParseId(request.Id), context.CancellationToken);
        if (entry.Status != Candidate || entry.WithEntryId is not null) throw RpcErrors.FailedPrecondition("Only options up for a vote can be voted on.");

        var existing = entry.Votes.FirstOrDefault(v => v.VoterSubject == caller.Subject);
        if (existing is not null)
        {
            // Voting again for the same option withdraws the vote.
            entry.Votes.Remove(existing);
        }
        else
        {
            // One vote per person per day and slot: move it here from any sibling option.
            await db.MealVotes
                .Where(v => v.VoterSubject == caller.Subject
                    && db.MealEntries.Any(m => m.Id == v.EntryId && m.Id != entry.Id && m.Date == entry.Date && m.Slot == entry.Slot && m.Status == Candidate))
                .ExecuteDeleteAsync(context.CancellationToken);
            entry.Votes.Add(new MealVoteEntity { VoterSubject = caller.Subject, VoterName = caller.Name, PersonId = person.Id, Person = person, CreatedAt = clock.GetUtcNow() });
        }

        // A vote cast is news; one withdrawn isn't.
        if (existing is null) await NotifyAsync(Notifications.PlanActivityKind.Voted, entry.Id, context);
        else await db.SaveChangesAsync(context.CancellationToken);
        return new VoteForMealEntryResponse { Entry = await ContractAsync(entry, caller.Subject, context.CancellationToken) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<ChooseMealEntryResponse> ChooseMealEntry(ChooseMealEntryRequest request, ServerCallContext context)
    {
        var entry = await LoadAsync(ParseId(request.Id), context.CancellationToken);
        if (entry.Status != Candidate) throw RpcErrors.FailedPrecondition("That meal is already planned.");
        if (entry.WithEntryId is not null) throw RpcErrors.FailedPrecondition("It's part of a meal: choose that instead.");

        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var starts = await weekRule.HoldAsync(db, context.CancellationToken);
        if (entry.Kind == LeftoversKind)
        {
            // The meal they come from may have changed since the leftovers were suggested.
            var source = entry.LeftoversOfEntryId is { } sourceId ? await LockAsync(sourceId, context.CancellationToken) : null;
            var problem = source is null
                ? "The meal these leftovers came from isn't on the plan any more."
                : LeftoversRules.CheckSource(LeftoversRules.KindOf(source), (MealEntryStatus)source.Status, source.CookedOn, entry.Date, settings.Get(MiseSettings.LeftoversLatest));
            if (problem is not null) throw RpcErrors.FailedPrecondition(problem);
            // An option takes nothing: the pizzas may be planned for another day by now.
            if (source!.PizzaMm is not null && PizzaRules.LeftoversProblem([.. PizzaRules.Leftovers(entry)], await PizzasLeftAsync(source.Id, context.CancellationToken)) is { } gone) throw RpcErrors.FailedPrecondition(gone);
        }

        await db.MealEntries
            .Where(m => m.Id != entry.Id && m.WithEntryId != entry.Id && m.Date == entry.Date && m.Slot == entry.Slot && m.Status == Candidate)
            .ExecuteDeleteAsync(context.CancellationToken);
        entry.Status = Planned;
        // Chosen, it joins the end of the slot's planned meals.
        entry.PlacedAt = clock.GetUtcNow();
        // An option was never bought for: once chosen it's bought in its own week.
        entry.ShoppingWeek = Weeks.StartOf(entry.Date, starts);
        entry.Votes.Clear();
        await db.SaveChangesAsync(context.CancellationToken);
        // What's served with it is planned with it.
        foreach (var dish in await DishesAsync(entry.Id, context.CancellationToken)) (dish.Status, dish.PlacedAt, dish.ShoppingWeek) = (Planned, entry.PlacedAt, entry.ShoppingWeek);
        await db.SaveChangesAsync(context.CancellationToken);
        foreach (var frozen in (await DishesAsync(entry.Id, context.CancellationToken)).Prepend(entry).Where(m => m.FreezerBatchId is not null))
        {
            // Planned now, so it takes what who's eating needs: typed servings in full, else as far as the batch goes.
            var batchId = frozen.FreezerBatchId!.Value;
            var batch = await db.FreezerBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId, context.CancellationToken);
            var target = await TargetAsync(frozen, context.CancellationToken);
            if (batch is null || batch.Portions == 0 || frozen.ServingsOverride > batch.Portions)
            {
                throw batch is null ? RpcErrors.FailedPrecondition($"{frozen.Title} is no longer in the freezer.") : ShortOf(batch, failedPrecondition: true);
            }

            frozen.PortionsTaken = Math.Min(target, batch.Portions);
            await TakeFromFreezerAsync(batchId, frozen.PortionsTaken, context.CancellationToken, frozen.Title);
            await db.SaveChangesAsync(context.CancellationToken);
        }

        // Planned now, its named eaters leave the other meals in the slot.
        await servings.ReconcileFreezerAsync([(entry.Date, entry.Slot)], context.CancellationToken);
        await NotifyAsync(Notifications.PlanActivityKind.Chosen, entry.Id, context);
        await tx.CommitAsync(context.CancellationToken);
        return new ChooseMealEntryResponse { Entry = await ContractAsync(entry, Caller(context).Subject, context.CancellationToken) };
    }

    [Authorize(Policy = MisePolicies.Freezer)]
    public override async Task<CookMealEntryResponse> CookMealEntry(CookMealEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var entry = await LoadAsync(ParseId(request.Id), ct);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Status != Planned) throw RpcErrors.FailedPrecondition("Pick an option before cooking it.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already marked cooked.");
        if (request.HasExtraToFreeze)
        {
            if (request.ExtraToFreeze is < 0 or > 100) throw RpcErrors.Invalid("extra_to_freeze", "Extra to freeze must be between 0 and 100.");
            if (entry.PizzaMm is not null && request.ExtraToFreeze > 0 && (await PizzasLeftAsync(entry.Id, ct)).Spare is var spare && request.ExtraToFreeze > spare)
                throw RpcErrors.Invalid("extra_to_freeze", spare == 0 ? $"There's no {PizzaRules.One(entry.Each)} left over to freeze." : $"Only {PizzaRules.Pizzas(spare, entry.Each)} left over.");
            if (entry.Kind == (short)MealKind.Recipe || entry.PizzaMm is not null) entry.ExtraToFreeze = request.ExtraToFreeze;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cooked = await db.MealEntries.Where(m => m.Id == entry.Id || m.WithEntryId == entry.Id).Select(m => m.Id).ToListAsync(ct);
        // Cooked sooner than planned, it keeps from today.
        if (entry.CookAheadOn is { } planned && Weeks.Today(clock, zones) < planned) await cooking.SetCookedOnAsync(entry, Weeks.Today(clock, zones), ct);
        await cooking.MarkCookedAsync(entry, entry.ExtraToFreeze, entry.CookedOn, ct);

        await db.SaveChangesAsync(ct);
        var ended = await cooks.EndRestingAsync([entry.Id], ct);
        await listeners.TakeBackMealsAsync(cooked, ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(ended);
        return new CookMealEntryResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<SkipMealEntryResponse> SkipMealEntry(SkipMealEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        var reason = request.Reason.Trim();
        if (reason.Length > 200) throw RpcErrors.Invalid("reason", "Keep the reason to 200 characters.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Locked so leftovers can't be added to it, or it be removed, while it's being skipped.
        var locked = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        if (locked.Status != Planned) throw RpcErrors.FailedPrecondition("Only planned meals can be skipped.");
        var dishes = await DishesAsync(id, ct);
        var leftovers = await LeftoversToGoAsync([id, .. dishes.Select(d => d.Id)], request.WithLeftovers, ct);
        var ended = await cooks.EndRestingAsync([id, .. leftovers.Select(m => m.Id)], ct);
        await RemoveAsync(leftovers, ct);

        // Freezer meals that weren't had go back in the freezer, as they do when removed.
        await PutBackAsync([locked, .. dishes], ct);

        var entry = await LoadAsync(id, ct);
        foreach (var skipped in dishes.Prepend(entry))
        {
            if (skipped is { Cooked: false, FreezerBatchId: not null }) skipped.PortionsTaken = 0;
            skipped.Status = Skipped;
            skipped.Reason = reason;
        }

        await db.SaveChangesAsync(ct);
        // A skipped meal is nobody's dinner: its eaters go back to the others in the slot.
        await servings.ReconcileFreezerAsync([(entry.Date, entry.Slot), .. leftovers.Select(m => (m.Date, m.Slot))], ct);
        await listeners.TakeBackMealsAsync([id, .. dishes.Concat(leftovers).Select(d => d.Id)], ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(ended);
        return new SkipMealEntryResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<MoveMealEntryResponse> MoveMealEntry(MoveMealEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        var errors = new Dictionary<string, string>();
        if (!Weeks.TryParse(request.Date, out var toDate)) errors["date"] = "Give the day as YYYY-MM-DD.";
        if (!MealSlots.IsSlot(request.Slot)) errors["slot"] = MealSlots.Choose;
        var reason = request.Reason.Trim();
        if (reason.Length > 200) errors["reason"] = "Keep the reason to 200 characters.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(db, ct);
        // Locked so leftovers can't be added to it, or it be removed, while it moves.
        var locked = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        if (locked.WithEntryId is not null) throw RpcErrors.FailedPrecondition("It moves with the meal it's part of: move that instead.");
        var today = Weeks.Today(clock, zones);
        var from = Min(Min(locked.Date, toDate), today).AddDays(-LeftoversRules.MaxDays);
        var (latest, nights) = (settings.Get(MiseSettings.LeftoversLatest), settings.Get(MiseSettings.FreeNightReach));
        var until = Max(Max(locked.Date, toDate), today).AddDays(nights + 7);
        var rows = await db.MealEntries
            .Where(m => m.Date >= from && m.Date <= until && m.Status != Skipped)
            .ToListAsync(ct);
        // The planner moves whole meals; their dishes go along after.
        var dishes = rows.Where(r => r.WithEntryId is not null).ToLookup(r => r.WithEntryId!.Value);
        var keeps = settings.Get(MiseSettings.FridgeDays);
        // One cooked ahead stays cooked on its day while that still does.
        DateOnly? AheadFor(MealEntryEntity r, DateOnly date) => date == r.Date ? r.CookAheadOn : CookAheads.AfterMove(r.CookAheadOn, date, r.Cooked, today, keeps);
        var items = rows.Where(r => r.WithEntryId is null).Select(r => new PlanItem(r.Id, r.Date, (MealSlot)r.Slot, LeftoversRules.KindOf(r), (MealEntryStatus)r.Status, r.LeftoversOfEntryId)
        {
            CookedFor = date => AheadFor(r, date) ?? date, CookedNow = r.CookedOn,
        }).ToList();

        MovePlan plan;
        try
        {
            plan = MovePlanner.Plan(id, toDate, request.Slot, request.Swap, items, today, latest, nights, rows.ToDictionary(r => r.Id, r => r.Title));
        }
        catch (MoveRefusedException refused)
        {
            throw RpcErrors.FailedPrecondition(refused.Message);
        }

        // The day a move takes a meal to is another time to start it. One brought forward may still need thawing; one put off is told of again.
        var (moved, putOff) = (new List<Guid>(), new List<Guid>());
        IReadOnlyList<(Guid Id, long Version)> following = [];
        plan = plan with { Moves = [.. plan.Moves.SelectMany(m => dishes[m.Id].Select(d => new Relocation(d.Id, m.Date, m.Slot)).Prepend(m))] };
        CheckDishLeftovers(rows, plan.Moves, latest, AheadFor);
        if (plan.Moves.Count > 0)
        {
            var byId = rows.ToDictionary(r => r.Id);
            var moving = plan.Moves.Select(m => m.Id).ToList();
            var oldWeeks = plan.Moves.Select(m => byId[m.Id].ShoppingWeek).Distinct().ToList();
            var shopped = (await ShoppedMarks.ReadAsync(db, oldWeeks, ct)).Keys.ToHashSet();
            // Who's eating changes in every slot a meal leaves or lands in.
            var touched = plan.Moves.SelectMany(m => new[] { (byId[m.Id].Date, byId[m.Id].Slot), (m.Date, (short)m.Slot) }).ToHashSet();
            var placedAt = clock.GetUtcNow();
            var movedParts = (await db.MealEntryParts.Where(p => moving.Contains(p.EntryId)).ToListAsync(ct)).ToLookup(p => p.EntryId);

            foreach (var move in plan.Moves)
            {
                var row = byId[move.Id];
                if (row.Status == Candidate)
                {
                    // One vote per person per day and slot: a vote already cast on another option there stands.
                    var slot = (short)move.Slot;
                    await db.MealVotes
                        .Where(v => v.EntryId == row.Id && db.MealVotes.Any(o => o.VoterSubject == v.VoterSubject && o.EntryId != row.Id
                            && db.MealEntries.Any(m => m.Id == o.EntryId && m.Date == move.Date && m.Slot == slot && m.Status == Candidate && !moving.Contains(m.Id))))
                        .ExecuteDeleteAsync(ct);
                }

                // A bought meal stays on the list it was bought on; otherwise it's bought for in its new week.
                var (cookedOn, cookAhead) = (row.CookedOn, AheadFor(row, move.Date));
                row.ShoppingWeek = ShoppingWeeks.AfterMove(row.ShoppingWeek, cookAhead ?? move.Date, shopped.Contains(row.ShoppingWeek),
                    ShoppingWeeks.IsBought((MealKind)row.Kind, (MealEntryStatus)row.Status), starts);
                if (row.Date != move.Date) moved.Add(row.Id);
                if (row.Date < move.Date) putOff.Add(row.Id);
                // A part someone put on a day goes with its meal, at the same time; one that's done stays when it was.
                foreach (var part in movedParts[row.Id].Where(p => p.StartAt is not null && p.DoneAt is null))
                    part.StartAt = DaysLater(part.StartAt!.Value, (cookAhead ?? move.Date).DayNumber - cookedOn.DayNumber);
                (row.CookAheadOn, row.CookAheadAt) = (cookAhead, cookAhead is null ? null : row.CookAheadAt);
                row.Date = move.Date;
                row.Slot = (short)move.Slot;
                // It joins the end of its new slot (meals moved together keep their order: ties go by when they were added).
                row.PlacedAt = placedAt;
            }

            var entry = byId[id];
            entry.MovedFrom = locked.Date;
            entry.Reason = reason;
            // A planned meal landing on an open vote settles it, as choosing would.
            var closed = plan.ClosedCandidates.ToList();
            if (closed.Count > 0) await db.MealEntries.Where(m => closed.Contains(m.Id) || (m.WithEntryId != null && closed.Contains(m.WithEntryId.Value))).ExecuteDeleteAsync(ct);
            await db.SaveChangesAsync(ct);
            await servings.ReconcileFreezerAsync(touched, ct);
            following = await cooks.FollowAsync(await ServedAsync(rows.Where(r => moving.Contains(r.Id) && r.WithEntryId is null), ct), ct);
        }

        List<string> over = [.. moved.Select(Notifications.MealNotices.Start), .. moved.Select(Notifications.MealNotices.Part), .. putOff.Select(Notifications.MealNotices.Thaw)];
        if (over.Count > 0) await db.TakeBackAsync(MiseModule.Id, over, ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(following);
        return new MoveMealEntryResponse { Entry = await ContractAsync(await LoadAsync(id, ct), Caller(context).Subject, ct) };
    }

    /// <summary>Refuses a move that would leave a dish's leftovers (or a dish that is leftovers) too long after their meal.</summary>
    private static void CheckDishLeftovers(List<MealEntryEntity> rows, IReadOnlyList<Relocation> moves, int latest, Func<MealEntryEntity, DateOnly, DateOnly?> aheadFor)
    {
        var byId = rows.ToDictionary(r => r.Id);
        var moved = moves.ToDictionary(m => m.Id, m => m.Date);
        foreach (var row in rows)
        {
            if (row.LeftoversOfEntryId is not { } sourceId || !byId.TryGetValue(sourceId, out var source)) continue;
            if (row.WithEntryId is null && source.WithEntryId is null) continue; // the planner's to check
            if (!moved.ContainsKey(row.Id) && !moved.ContainsKey(sourceId)) continue;
            if (LeftoversRules.CheckSource(LeftoversRules.KindOf(source), (MealEntryStatus)source.Status, moved.TryGetValue(sourceId, out var to) ? aheadFor(source, to) ?? to : source.CookedOn,
                    moved.GetValueOrDefault(row.Id, row.Date), LeftoversRules.OrAsFar(latest, source.CookedOn, row.Date)) is not null)
            {
                var why = LeftoversRules.Window(latest);
                throw RpcErrors.FailedPrecondition($"{row.Title}: {char.ToLowerInvariant(why[0])}{why[1..]}");
            }
        }
    }

    /// <summary>The dishes served with a meal, tracked.</summary>
    private async Task<List<MealEntryEntity>> DishesAsync(Guid id, CancellationToken ct) =>
        await db.MealEntries.Where(m => m.WithEntryId == id).OrderBy(m => m.PlacedAt).ThenBy(m => m.Id).ToListAsync(ct);

    /// <summary>What has to go with these: <see cref="LeftoversOfAsync"/>, locked. Without <paramref name="asked"/>, that there are any is refused.</summary>
    private async Task<List<MealEntryEntity>> LeftoversToGoAsync(List<Guid> from, bool asked, CancellationToken ct)
    {
        var going = await LeftoversOfAsync(from, true, ct);
        if (going.Count == 0 || asked) return going;
        throw RpcErrors.FailedPrecondition(LeftoversRules.InUseMessage([.. going.Where(m => m.LeftoversOfEntryId is { } of && from.Contains(of))
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).Select(m => (m.Date, (MealSlot)m.Slot, m.WithEntryId is not null))]));
    }

    /// <summary>
    /// The leftovers still to be eaten that come from these, with what's served with them, and any made from those in turn. Leftovers that
    /// are themselves part of the meal go with it anyway, and eaten or skipped ones are what happened: they stay.
    /// </summary>
    private async Task<List<MealEntryEntity>> LeftoversOfAsync(List<Guid> from, bool hold, CancellationToken ct)
    {
        List<MealEntryEntity> going = [];
        List<Guid> seen = [.. from];
        async Task<List<Guid>> AddAsync(IQueryable<MealEntryEntity> more)
        {
            more = more.AsNoTracking().OrderBy(m => m.Id);
            var found = await (hold ? more.ForUpdate() : more).ToListAsync(ct);
            going.AddRange(found);
            List<Guid> ids = [.. found.Select(m => m.Id)];
            seen = [.. seen, .. ids];
            return ids;
        }

        for (var next = from; next.Count > 0;)
        {
            var (sources, known) = (next, seen);
            var meals = await AddAsync(db.MealEntries.Where(m =>
                m.LeftoversOfEntryId != null && sources.Contains(m.LeftoversOfEntryId.Value) && !known.Contains(m.Id) && !m.Cooked && m.Status != Skipped));
            known = seen;
            next = [.. meals, .. await AddAsync(db.MealEntries.Where(m => m.WithEntryId != null && meals.Contains(m.WithEntryId.Value) && !known.Contains(m.Id)))];
        }

        return going;
    }

    /// <summary>A meal and its dishes, and the leftovers that would go with them if asked for.</summary>
    private async Task<System.Linq.Expressions.Expression<Func<MealEntryEntity, bool>>> PartsAsync(Guid id, bool withLeftovers, CancellationToken ct)
    {
        if (!withLeftovers) return m => m.Id == id || m.WithEntryId == id;
        var own = await db.MealEntries.Where(m => m.Id == id || m.WithEntryId == id).Select(m => m.Id).ToListAsync(ct);
        List<Guid> all = [.. own, .. (await LeftoversOfAsync(own, false, ct)).Select(m => m.Id)];
        return m => all.Contains(m.Id);
    }

    /// <summary>Takes these off the plan. Planned freezer meals that weren't eaten go back in the freezer.</summary>
    /// <param name="chosenOff">They go because something else was chosen, which says itself what is bought instead.</param>
    private async Task RemoveAsync(IReadOnlyList<MealEntryEntity> going, CancellationToken ct, bool chosenOff = false)
    {
        List<Guid> ids = [.. going.Select(m => m.Id)];
        if (!chosenOff) await DropChoicesAsync([.. going.Where(m => m.WithEntryId is { } with && !ids.Contains(with))], ct);
        // The dishes first: they point at the meals.
        await db.MealEntries.Where(m => m.WithEntryId != null && ids.Contains(m.Id)).ExecuteDeleteAsync(ct);
        await db.MealEntries.Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync(ct);
        await PutBackAsync(going, ct);
    }

    /// <summary>Puts back the portions planned, uneaten freezer meals took.</summary>
    private async Task PutBackAsync(IEnumerable<MealEntryEntity> entries, CancellationToken ct)
    {
        foreach (var entry in entries.Where(e => e is { Status: Planned, Cooked: false, PortionsTaken: > 0, FreezerBatchId: not null }).OrderBy(e => e.FreezerBatchId))
        {
            var portions = entry.PortionsTaken;
            await db.FreezerBatches.Where(b => b.Id == entry.FreezerBatchId)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.Portions, b => Math.Min(100, b.Portions + portions)), ct);
        }
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<SetMealEntryEatersResponse> SetMealEntryEaters(SetMealEntryEatersRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        var errors = new Dictionary<string, string>();
        if (request.Servings is < 0 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        var eaterIds = await EaterIdsAsync(request.EaterIds, errors, ct);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Locked so a planned freezer meal's portions move once, whoever else changes it.
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.FreezerCook) throw RpcErrors.FailedPrecondition("Nobody eats a meal cooked just for the freezer: change its portions instead.");

        // Changed in place: a row kept is the same tracked row.
        entry.Eaters.RemoveAll(x => !eaterIds.Contains(x.PersonId));
        entry.Eaters.AddRange(eaterIds.Where(p => entry.Eaters.All(x => x.PersonId != p)).Select(p => new MealEntryEaterEntity { EntryId = entry.Id, PersonId = p }));
        entry.ServingsOverride = request.Servings > 0 ? request.Servings : null;
        await db.SaveChangesAsync(ct);

        if (entry is { Status: Planned, Cooked: false, FreezerBatchId: { } batchId })
        {
            // Explicit: more portions come out of the batch (refused when it's short), fewer go back.
            var target = await TargetAsync(entry, ct);
            var more = target - entry.PortionsTaken;
            if (more > 0)
            {
                await TakeFromFreezerAsync(batchId, more, ct, entry.FreezerBatch?.Name ?? entry.Title);
            }
            else if (more < 0)
            {
                await db.FreezerBatches.Where(b => b.Id == batchId)
                    .ExecuteUpdateAsync(u => u.SetProperty(b => b.Portions, b => Math.Min(100, b.Portions - more)).SetProperty(b => b.UpdatedAt, clock.GetUtcNow()), ct);
            }

            entry.PortionsTaken = target;
            await db.SaveChangesAsync(ct);
        }

        // The others in the slot gain or lose the people this meal named.
        await servings.ReconcileFreezerAsync([(entry.Date, entry.Slot)], ct);
        await tx.CommitAsync(ct);
        return new SetMealEntryEatersResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    // Anyone in the household may: what's picked is a suggestion like a vote, and the class policy still needs a member.
    public override async Task<SetMealEntryPicksResponse> SetMealEntryPicks(SetMealEntryPicksRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        if (IngredientPicking.Problem(request.Picks) is { } problem) throw RpcErrors.Invalid("picks", problem);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        if (entry.Kind != RecipeKind || entry.RecipeId is null) throw RpcErrors.Invalid("picks", NotPickable);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");

        entry.Picks = IngredientPicking.Store(request.Picks);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SetMealEntryPicksResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<SetMealEntryPizzaResponse> SetMealEntryPizza(SetMealEntryPizzaRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        if (request.Pizza is not { } pizza) throw RpcErrors.Invalid("pizza", "Say which pizzas.");
        if (PizzaRules.Problem(pizza) is { } problem) throw RpcErrors.Invalid("pizza", problem);

        // Only its pizzas and its dough are said: the rest of what's in it stays, and what's made for it follows. Its parts' rules are for who was shown them.
        await ChangeChosenAsync(id, checkParts: false, async entry =>
        {
            if (entry.PizzaMm is null or 0) throw RpcErrors.Invalid("pizza", "That meal isn't pizza.");
            var chosen = ChosenOf(entry, frozen: true);
            chosen.Several = pizza.Clone();
            if (request.RecipeId.Length > 0 && request.RecipeId != entry.RecipeId?.ToString())
            {
                var dough = Guid.TryParse(request.RecipeId, out var doughId) ? await db.Recipes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == doughId, ct) : null;
                if (dough is null) throw RpcErrors.Invalid("recipe_id", "That recipe doesn't exist.");
                if (dough.Bases == 0) throw RpcErrors.Invalid("recipe_id", PizzaRules.NotADough);
                var line = chosen.Lines.FirstOrDefault(l => l.Meal is { Make: true } of && of.RecipeId == entry.RecipeId?.ToString());
                if (line is null) chosen.Lines.Insert(0, line = new Ingredient());
                (line.Name, line.Meal) = (dough.Title, new MealLine { Part = MealPartKind.Base, Word = line.Meal?.Word ?? "", RecipeId = dough.Id.ToString(), Make = true });
            }

            return chosen;
        }, ct);
        return new SetMealEntryPizzaResponse { Entry = await ContractAsync(await LoadAsync(id, ct), Caller(context).Subject, ct) };
    }

    /// <summary>Puts checked pizzas on a meal that has none.</summary>
    private void SetPizzas(MealEntryEntity entry, MealPizza pizza)
    {
        var usual = settings.Get(MiseSettings.PizzaSize);
        // Burgers have no size: their lines are for one each.
        if (entry.Each.Length > 0) usual = 0;
        entry.PizzaMm = entry.Each.Length > 0 ? 0 : pizza.SizeMm == 0 ? usual : pizza.SizeMm;
        entry.PizzasTonight = pizza.HasTonight ? pizza.Tonight : null;
        foreach (var (kind, n) in pizza.Pizzas.Select((p, n) => (p, n)))
        {
            var row = PizzaRules.ToEntity(kind.Name, kind.Count, kind.Toppings, entry.Each.Length > 0 ? 0 : kind.WrittenMm, usual, n, clock.GetUtcNow());
            row.EntryId = entry.Id;
            entry.Pizzas.Add(row);
        }
    }

    /// <summary>A pizza meal's pizzas as they are now: how many are left, and of which. Read while the meal is locked.</summary>
    private async Task<MealPizza> PizzasLeftAsync(Guid id, CancellationToken ct)
    {
        var meal = await db.MealEntries.AsNoTracking().Include(m => m.Recipe).Include(m => m.Pizzas).ThenInclude(p => p.Toppings).AsSplitQuery().SingleAsync(m => m.Id == id, ct);
        return PizzaRules.ToContract(meal, (await servings.ResolveAsync([meal], ct))[id].Servings, (await LeftoversFromAsync([id], ct))[id], settings.Get(MiseSettings.PizzaSize), settings.Inches())!;
    }

    // Anyone in the household may, like picks: when dinner's on is the family's to say.
    public override async Task<SetMealEntryServeTimeResponse> SetMealEntryServeTime(SetMealEntryServeTimeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        if (!ServeTimes.TryParse(request.ServeTime, out var serveTime)) throw RpcErrors.Invalid("serve_time", ServeTimes.Problem);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        // A dish is served with its meal, so its time is the meal's.
        if (locked.WithEntryId is { } mainId)
        {
            id = mainId;
            _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        }

        var entry = await LoadAsync(id, ct);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");

        var changed = entry.ServeTime != serveTime;
        entry.ServeTime = serveTime;
        await db.SaveChangesAsync(ct);
        var following = await cooks.FollowAsync(await ServedAsync([entry], ct), ct);
        // It's told again if the new time comes round.
        if (changed) await db.TakeBackAsync(MiseModule.Id, [Notifications.MealNotices.Start(entry.Id), .. (await DishesAsync(entry.Id, ct)).Select(d => d.Id).Prepend(entry.Id).Select(Notifications.MealNotices.Part)], ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(following);
        return new SetMealEntryServeTimeResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    // Anyone in the household may, like the serve time: whoever's making the dough knows when they can.
    public override async Task<MoveMealPartResponse> MoveMealPart(MoveMealPartRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (entry, meal) = await PartAsync(request.Id, request.Number, ct);
        var number = request.Number;
        if (meal.Over(number - 1)) throw RpcErrors.FailedPrecondition("That's done already.");
        DateTimeOffset? at = null;
        if (request.Date.Length > 0)
        {
            if (!Weeks.TryParse(request.Date, out var date)) throw RpcErrors.Invalid("date", "Give the day as YYYY-MM-DD.");
            if (!ServeTimes.TryParse(request.Time, out var time) || time is null) throw RpcErrors.Invalid("time", ServeTimes.Problem);
            if (meal.Times.ReadyAt is { } ready)
                throw RpcErrors.FailedPrecondition($"There isn't time for it to be ready on {Day(entry.Date)}. Move the meal to {Day(parts.DayOf(ready))} or later first.");
            var (from, to) = (meal.Times.Parts[number - 1].Earliest, meal.Times.Parts[number - 1].Latest);
            at = ServeTimes.At(date, time.Value, zones.Home).ToUniversalTime();
            if (at < from || at > to)
                throw RpcErrors.Invalid("time", from == to ? $"To be ready in time it has to be {DayAndTime(from)}." : $"To be ready in time it has to be from {DayAndTime(from)} to {DayAndTime(to)}.");
        }

        var row = await db.MealEntryParts.FirstOrDefaultAsync(p => p.EntryId == entry.Id && p.Number == number, ct);
        if (row is null && at is not null) db.MealEntryParts.Add(row = new MealEntryPartEntity { EntryId = entry.Id, Number = (short)number });
        if (row is not null) row.StartAt = at;
        await db.SaveChangesAsync(ct);
        await listeners.TakeBackAsync(Notifications.MealNotices.Part(entry.Id), ct);
        await tx.CommitAsync(ct);
        return new MoveMealPartResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    public override async Task<SetMealPartDoneResponse> SetMealPartDone(SetMealPartDoneRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var now = clock.GetUtcNow();
        var at = request.DoneTime?.ToDateTimeOffset() ?? now;
        if (request.Done && (at > now.AddMinutes(1) || at < now.AddDays(-2 * LongWait.DaysAhead))) throw RpcErrors.Invalid("done_time", "Say when it was done: not later than now.");

        // Before the meal is held: somebody new here is added in a transaction of their own.
        var me = await people.EnsureCallerAsync(context.GetHttpContext().User, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (entry, meal) = await PartAsync(request.Id, request.Number, ct);
        var main = entry.WithEntryId ?? entry.Id;
        if (await db.CookSessions.AnyAsync(s => s.MealEntryId == main && s.State == CookSessionEntity.Active, ct))
            throw RpcErrors.FailedPrecondition("It's being cooked in Mise: tick the steps off there.");
        await parts.SetDoneAsync(meal, request.Number, request.Done ? at : null, me.Id, ct);
        await db.SaveChangesAsync(ct);
        await listeners.TakeBackAsync(Notifications.MealNotices.Part(entry.Id), ct);
        await tx.CommitAsync(ct);
        return new SetMealPartDoneResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    /// <summary>A planned meal still to be had and one of its early parts, locked.</summary>
    private async Task<(MealEntryEntity Entry, PartsOfMeal Meal)> PartAsync(string mealId, int number, CancellationToken ct)
    {
        var id = ParseId(mealId);
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");
        return (await parts.ForAsync([entry], ct)).GetValueOrDefault(id) is { } meal && number >= 1 && number <= meal.Early ? (entry, meal) : throw RpcErrors.NotFound("Part");
    }

    // Anyone who plans may: it changes what's bought when, as moving it does.
    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<SetMealEntryCookAheadResponse> SetMealEntryCookAhead(SetMealEntryCookAheadRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        DateOnly? on = null;
        if (request.Date.Length > 0) on = Weeks.TryParse(request.Date, out var day) ? day : throw RpcErrors.Invalid("date", "Give the day as YYYY-MM-DD.");
        if (!ServeTimes.TryParse(request.StartTime, out var at)) throw RpcErrors.Invalid("start_time", ServeTimes.Problem);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(db, ct);
        // Locked so its leftovers and dishes stay as they are while its day changes.
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        var cookFrom = (await CookFromAsync([entry], ct)).GetValueOrDefault(id);
        if (CookAheads.Refusal(entry, (MealCooking.RecipeToCook(entry) ?? cookFrom) is not null) is { } refusal) throw RpcErrors.FailedPrecondition(refusal);
        if (on is { } cook)
        {
            if (CookAheads.Problem(cook, entry.Date, Weeks.Today(clock, zones), settings.Get(MiseSettings.FridgeDays)) is { } problem) throw RpcErrors.Invalid("date", problem);
            at ??= settings.Get(MiseSettings.EarlyStepsAt);
        }

        var dishes = await DishesAsync(id, ct);
        List<Guid> made = [id, .. dishes.Select(d => d.Id)];
        var leftovers = await db.MealEntries.Where(m => m.LeftoversOfEntryId != null && made.Contains(m.LeftoversOfEntryId.Value) && !made.Contains(m.Id) && m.Status != Skipped && !m.Cooked).Select(m => m.Date).ToListAsync(ct);
        if (CookAheads.LeftoversProblem(on ?? entry.Date, leftovers, settings.Get(MiseSettings.LeftoversLatest)) is { } tooLong && (on ?? entry.Date) != entry.CookedOn) throw RpcErrors.Invalid("date", tooLong);

        var changed = entry.CookAheadOn != on || entry.CookAheadAt != (on is null ? null : at);
        if (changed)
        {
            var shopped = (await ShoppedMarks.ReadAsync(db, [.. made.Count == 1 ? [entry.ShoppingWeek] : dishes.Select(d => d.ShoppingWeek).Append(entry.ShoppingWeek).Distinct()], ct)).Keys.ToHashSet();
            foreach (var row in dishes.Prepend(entry))
            {
                // What's bought already stays on the list it was bought on.
                row.ShoppingWeek = ShoppingWeeks.AfterMove(row.ShoppingWeek, on ?? row.Date, shopped.Contains(row.ShoppingWeek), ShoppingWeeks.IsBought((MealKind)row.Kind, (MealEntryStatus)row.Status), starts);
                (row.CookAheadOn, row.CookAheadAt) = (on, on is null ? null : at);
            }

            // The day chosen is when it's cooked, whatever was said of its parts before: they're worked back from here.
            foreach (var part in await db.MealEntryParts.Where(p => made.Contains(p.EntryId) && p.StartAt != null && p.DoneAt == null).ToListAsync(ct)) part.StartAt = null;
            await db.SaveChangesAsync(ct);
        }

        var following = changed ? await cooks.FollowAsync(await ServedAsync([entry], ct), ct) : [];
        // Told again when the new day comes round.
        if (changed) await listeners.TakeBackMealsAsync(made, ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(following);
        return new SetMealEntryCookAheadResponse { Entry = await ContractAsync(await LoadAsync(id, ct), Caller(context).Subject, ct) };
    }

    /// <summary>When the cooking of each of these has to be done: when it's served, or ready when it's cooked ahead.</summary>
    private async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ServedAsync(IEnumerable<MealEntryEntity> meals, CancellationToken ct)
    {
        var all = meals.ToList();
        var ready = await ReadyAsync(all, ct);
        return all.ToDictionary(m => m.Id, m => m.CookAheadOn is null ? ServeTimes.At(m.Date, MealParts.ServedAt(m, settings), zones.Home) : ready.GetValueOrDefault(m.Id, preps.StartOf(m)));
    }

    /// <summary>When those cooked ahead are ready, by the meal's id (a dish's is its meal's).</summary>
    private Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadyAsync(IReadOnlyCollection<MealEntryEntity> entries, CancellationToken ct) =>
        preps.ReadyAsync([.. entries.Where(e => e is { CookAheadOn: not null, Cooked: false }).Select(e => e.WithEntryId ?? e.Id).Distinct()], ct);

    /// <summary>Open cook pages of a meal that went with it look again.</summary>
    private async Task TellCooksAsync(IEnumerable<(Guid Id, long Version)> changed)
    {
        foreach (var (id, version) in changed) await cookNews.ChangedAsync(id, version);
    }

    private static string Day(DateOnly date) => date.ToString("ddd d MMM", System.Globalization.CultureInfo.GetCultureInfo("en-AU"));

    private string DayAndTime(DateTimeOffset at) => $"{Day(parts.DayOf(at))}, {Notifications.NotificationRules.Clock(at, zones.Home)}";

    /// <summary>The same time of day that many days later, whether or not the clocks change between.</summary>
    private DateTimeOffset DaysLater(DateTimeOffset at, int days)
    {
        var local = TimeZoneInfo.ConvertTime(at, zones.Home).DateTime;
        return ServeTimes.At(DateOnly.FromDateTime(local).AddDays(days), TimeOnly.FromDateTime(local), zones.Home).ToUniversalTime();
    }

    // Anyone in the household may, like the serve time: whoever weighs the meat says so. A dish's weight is its own.
    public override async Task<SetMealEntryRoastResponse> SetMealEntryRoast(SetMealEntryRoastRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        var clearing = request.WeightGrams == 0;
        if (!clearing && !MealRoasts.IsWeight(request.WeightGrams)) throw RpcErrors.Invalid("weight_grams", MealRoasts.WeightProblem);
        if (!System.Enum.IsDefined(request.Doneness)) throw RpcErrors.Invalid("doneness", "Unknown doneness.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");
        if (!clearing) await CheckRoastAsync(entry, request.WeightGrams, request.WeightOnly ? Contracts.Cooking.V1.Doneness.Unspecified : request.Doneness, ct);

        var was = (entry.WeightGrams, entry.Doneness);
        entry.WeightGrams = clearing ? null : request.WeightGrams;
        if (!request.WeightOnly) entry.Doneness = clearing ? null : (short)request.Doneness;
        if (was != (entry.WeightGrams, entry.Doneness)) db.TakeBack(MiseModule.Id, Notifications.MealNotices.Start(entry.WithEntryId ?? entry.Id));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SetMealEntryRoastResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    /// <summary>Refuses a weight for a meal that isn't a recipe asking for one, and a doneness its guide has no timing for.</summary>
    private async Task CheckRoastAsync(MealEntryEntity entry, int grams, Contracts.Cooking.V1.Doneness doneness, CancellationToken ct)
    {
        if (grams == 0) return;
        if (entry.Kind != RecipeKind || entry.RecipeId is not { } recipeId || await Cooking.CookPlanSource.LoadAsync(db, recipeId, ct) is not var (recipe, profile)
            || !Cooking.CookPlanner.NeedsWeight(recipe))
        {
            throw RpcErrors.Invalid("weight_grams", MealRoasts.NoWeight);
        }

        if (profile is not null && Cooking.CookPlanner.DonenessError(profile, doneness) is { } problem) throw RpcErrors.Invalid("doneness", problem);
    }

    // Anyone in the household may, like the serve time: offering to cook is everyone's to do.
    public override async Task<SetMealEntryCooksResponse> SetMealEntryCooks(SetMealEntryCooksRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        var errors = new Dictionary<string, string>();
        var cookIds = await PeopleIdsAsync(request.PersonIds, "person_ids", errors, ct);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        // A dish is cooked with its meal, so its cooks are the meal's.
        if (locked.WithEntryId is { } mainId)
        {
            id = mainId;
            _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        }

        var entry = await LoadAsync(id, ct);
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");

        // Changed in place: a row kept is the same tracked row.
        entry.Cooks.RemoveAll(x => !cookIds.Contains(x.PersonId));
        entry.Cooks.AddRange(cookIds.Where(p => entry.Cooks.All(x => x.PersonId != p)).Select(p => new MealEntryCookEntity { EntryId = entry.Id, PersonId = p }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SetMealEntryCooksResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    /// <summary>Saves what the caller did with whatever else is to be saved, for the others to be told: part of the change, so before it's committed.</summary>
    private async Task NotifyAsync(Notifications.PlanActivityKind what, Guid entryId, ServerCallContext context)
    {
        var (subject, name) = Caller(context);
        db.PlanNews.Add(new PlanNewsEntity { Id = Guid.CreateVersion7(), What = what, EntryId = entryId, ActorSubject = subject, ActorName = name, At = clock.GetUtcNow() });
        await db.SaveChangesAsync(context.CancellationToken);
    }

    private const string NotPickable = "Only a recipe meal has anything to pick from.";

    /// <summary>Why picks can't be taken as given: too many, or a name longer than any line's.</summary>
    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<SetMealEntryExtraToFreezeResponse> SetMealEntryExtraToFreeze(SetMealEntryExtraToFreezeRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        if (request.ExtraToFreeze is < 0 or > 100) throw RpcErrors.Invalid("extra_to_freeze", "Extra to freeze must be between 0 and 100.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        if (entry.Kind != RecipeKind) throw RpcErrors.Invalid("extra_to_freeze", "Only a recipe you cook can have extra to freeze.");
        if (entry.PizzaMm is not null) throw RpcErrors.Invalid("extra_to_freeze", "Make more pizzas instead, and plan them for a later day.");
        if (entry.FreezerCook && request.ExtraToFreeze < 1) throw RpcErrors.Invalid("extra_to_freeze", "Say how many portions to freeze.");
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");

        entry.ExtraToFreeze = request.ExtraToFreeze;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SetMealEntryExtraToFreezeResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    /// <summary>Takes portions out of a batch, refusing (without a race) if there aren't enough left.</summary>
    private async Task TakeFromFreezerAsync(Guid batchId, int portions, CancellationToken ct, string? name = null)
    {
        var taken = await db.FreezerBatches
            .Where(b => b.Id == batchId && b.Portions >= portions)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.Portions, b => b.Portions - portions).SetProperty(b => b.UpdatedAt, clock.GetUtcNow()), ct);
        if (taken == 0)
        {
            var left = await db.FreezerBatches.Where(b => b.Id == batchId).Select(b => (int?)b.Portions).FirstOrDefaultAsync(ct);
            throw RpcErrors.FailedPrecondition(left is null
                ? $"{name ?? "That meal"} is no longer in the freezer."
                : $"Only {left} {Portions(left.Value)} of {name ?? "that meal"} left in the freezer.");
        }
    }

    private static string Portions(int n) => n == 1 ? "portion" : "portions";

    /// <summary>The refusal for a freezer batch without enough portions left.</summary>
    private static RpcException ShortOf(FreezerBatchEntity batch, bool failedPrecondition = false)
    {
        var message = batch.Portions == 0
            ? $"There's no {batch.Name} left in the freezer."
            : $"Only {batch.Portions} {Portions(batch.Portions)} of {batch.Name} left in the freezer.";
        return failedPrecondition ? RpcErrors.FailedPrecondition(message) : RpcErrors.Invalid("servings", message);
    }

    /// <summary>The portions a planned freezer meal should take: typed servings, else what who's eating needs.</summary>
    private async Task<int> TargetAsync(MealEntryEntity entry, CancellationToken ct)
    {
        var eating = (await servings.ResolveAsync([entry], ct))[entry.Id];
        return entry.ServingsOverride ?? eating.Needed;
    }

    /// <summary>Who's eating as asked for: de-duplicated, at most 20, every one in the household.</summary>
    private Task<IReadOnlyList<Guid>> EaterIdsAsync(IEnumerable<string> ids, Dictionary<string, string> errors, CancellationToken ct) =>
        PeopleIdsAsync(ids, "eater_ids", errors, ct);

    /// <summary>Person ids, each once: refused when one isn't in the household, or there are more than 20.</summary>
    private async Task<IReadOnlyList<Guid>> PeopleIdsAsync(IEnumerable<string> ids, string field, Dictionary<string, string> errors, CancellationToken ct)
    {
        const string NotInHousehold = "Someone on the list isn't in the household any more.";
        var parsed = new List<Guid>();
        foreach (var text in ids)
        {
            if (!Guid.TryParse(text, out var id))
            {
                errors[field] = NotInHousehold;
                return [];
            }

            if (!parsed.Contains(id)) parsed.Add(id);
        }

        if (parsed.Count > MaxEaters)
        {
            errors[field] = $"That's a lot: keep it to {MaxEaters}.";
            return [];
        }

        if (parsed.Count > 0 && await db.People.CountAsync(p => parsed.Contains(p.Id), ct) != parsed.Count)
        {
            errors[field] = NotInHousehold;
            return [];
        }

        return parsed;
    }

    private const string NoSuchMeal = "That meal doesn't exist.";

    private async Task<MealEntryEntity> LoadAsync(Guid id, CancellationToken ct) =>
        await db.MealEntries.Include(m => m.Recipe).ThenInclude(r => r!.Photos).Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines).Include(m => m.FreezerBatch).ThenInclude(b => b!.FinishRecipe).Include(m => m.TakeawayPlace).Include(m => m.LeftoversOf).ThenInclude(f => f!.Recipe).ThenInclude(r => r!.Photos).Include(m => m.With).ThenInclude(w => w!.Cooks)
            .Include(m => m.Votes).ThenInclude(v => v.Person)
            .Include(m => m.Eaters).Include(m => m.Cooks)
            .AsSplitQuery()
            .FirstOrDefaultAsync(m => m.Id == id, ct)
        ?? throw RpcErrors.NotFound("Meal");

    /// <summary>Reads an entry with a row lock held to the end of the transaction, so leftovers and their meal change one at a time.</summary>
    private async Task<MealEntryEntity?> LockAsync(Guid id, CancellationToken ct) =>
        await db.MealEntries.AsNoTracking().Where(m => m.Id == id).ForUpdate().FirstOrDefaultAsync(ct);

    /// <summary>The planned leftovers made from each of the given meals, by date.</summary>
    private async Task<ILookup<Guid, LeftoversUse>> LeftoversFromAsync(List<Guid> sourceIds, CancellationToken ct)
    {
        var later = await servings.LaterAsync(sourceIds, ct);
        return later.SelectMany(of => of.Select(m => (of.Key, Meal: m)))
            .ToLookup(m => m.Key, m => new LeftoversUse { EntryId = m.Meal.EntryId.ToString(), Date = Weeks.ToText(m.Meal.Date), Servings = m.Meal.Servings, PastFridge = m.Meal.PastFridge, Pizzas = { m.Meal.Pizzas ?? Array.Empty<LeftoverPizza>() } });
    }

    private async Task<MealEntry> ContractAsync(MealEntryEntity e, string me, CancellationToken ct)
    {
        var eating = await servings.ResolveAsync([e], ct);
        var warnings = await servings.WarningsAsync([e], eating, ct);
        return WithParts(ToContract(e, me, e.Kind == RecipeKind || e.PizzaMm is not null ? await LeftoversFromAsync([e.Id], ct) : null, eating[e.Id], warnings[e.Id], (await LikedAsync([e], ct))(e), (await CookFromAsync([e], ct)).GetValueOrDefault(e.Id), await ReadyAsync([e], ct)),
            (await parts.ForAsync([e], ct)).GetValueOrDefault(e.Id));
    }

    /// <summary>For each meal that's only a name, the recipe it's cooked from: the first of its dishes' (<see cref="MealCooking.CookFromAsync"/>).</summary>
    private Task<IReadOnlyDictionary<Guid, Guid?>> CookFromAsync(IEnumerable<MealEntryEntity> entries, CancellationToken ct) =>
        cooking.CookFromAsync([.. entries.Where(e => e.Kind == (short)MealKind.Note && e.WithEntryId is null).Select(e => e.Id)], ct);

    private MealEntry WithParts(MealEntry entry, PartsOfMeal? early)
    {
        if (early is null) return entry;
        entry.Parts.AddRange(parts.Contract(early));
        entry.ReadyFrom = parts.ReadyFrom(early);
        return entry;
    }

    /// <summary>How each meal's roasts are liked (<see cref="RoastsLiked"/>), in one look for them all.</summary>
    private async Task<Func<MealEntryEntity, Contracts.Cooking.V1.Doneness>> LikedAsync(IReadOnlyCollection<MealEntryEntity> entries, CancellationToken ct)
    {
        var alone = entries.Select(MealParts.CooksOf).Where(c => c.Count == 1).Select(c => c[0].PersonId).Distinct().ToList();
        var subjects = alone.Count == 0 ? [] : await db.People.AsNoTracking().Where(p => alone.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Subject, ct);
        return e => RoastsLiked.By(settings, MealParts.CooksOf(e) is [var one] ? subjects.GetValueOrDefault(one.PersonId) : null);
    }

    private MealEntry ToContract(MealEntryEntity e, string me, ILookup<Guid, LeftoversUse>? leftovers, Eating eating, IReadOnlyList<FoodWarning> warnings, Contracts.Cooking.V1.Doneness liked, Guid? cookFrom, IReadOnlyDictionary<Guid, DateTimeOffset> ready)
    {
        // The later days of a batch cooked ahead are shown as what it is (ADR-0019).
        var shows = e.Recipe ?? (e.LeftoversOf is { } whole && whole.CookedOn < whole.Date ? whole.Recipe : null);
        var entry = new MealEntry
        {
            Id = e.Id.ToString(),
            Date = Weeks.ToText(e.Date),
            Slot = (MealSlot)e.Slot,
            // A freezer meal links to the recipe its batch was made from, when there is one.
            RecipeId = (e.RecipeId ?? e.FreezerBatch?.RecipeId)?.ToString() ?? "",
            // The current name of what it links to; the snapshot once that's gone.
            RecipeTitle = PizzaRules.TitleOf(e),
            FreezerBatchId = e.FreezerBatchId?.ToString() ?? "",
            Kind = (MealKind)e.Kind,
            LeftoversOfEntryId = e.LeftoversOfEntryId?.ToString() ?? "",
            LeftoversSourceDate = e.LeftoversOf is { } source ? Weeks.ToText(source.Date) : "",
            LeftoversPastFridge = e.LeftoversOf is { } from && LeftoversRules.PastFridge(from.CookedOn, e.Date, settings.Get(MiseSettings.FridgeDays)),
            LeftoversCookedDate = e.LeftoversOf is { } made ? Weeks.ToText(made.CookedOn) : "",
            LeftoversMade = e.LeftoversOf is { Cooked: true },
            TakeawayPlaceId = e.TakeawayPlaceId?.ToString() ?? "",
            Note = e.Note,
            MenuUrl = e.TakeawayPlace?.MenuUrl ?? "",
            ExtraToFreeze = e.ExtraToFreeze,
            FreezerCook = e.FreezerCook,
            Cooked = e.Cooked,
            Servings = MealServings.ServingsOf(e, eating),
            ServingsFixed = eating.Fixed,
            // A planned freezer meal needs its typed servings, or what who's eating works out to.
            ServingsNeeded = e is { Kind: FreezerKind, Status: Planned } ? e.ServingsOverride ?? eating.Needed : eating.Needed,
            Status = (MealEntryStatus)e.Status,
            ShoppingWeek = Weeks.ToText(e.ShoppingWeek),
            MovedFrom = e.MovedFrom is { } movedFrom ? Weeks.ToText(movedFrom) : "",
            Reason = e.Reason,
            FrozenOn = e.FreezerBatch is { } batch ? Weeks.ToText(batch.FrozenOn) : "",
            FrozenPart = e.FreezerBatch?.Part ?? "",
            FinishRecipeId = e.FreezerBatch?.FinishRecipeId?.ToString() ?? "",
            FinishRecipeTitle = e.FreezerBatch?.FinishRecipe?.Title ?? "",
            Equipment = (shows ?? e.FreezerBatch?.FinishRecipe) is { } cooks ? RecipeEquipment.Shown(cooks) : Contracts.Recipes.V1.Equipment.Unspecified,
            Photo = shows?.Main(),
            WithEntryId = e.WithEntryId?.ToString() ?? "",
            WithTitle = e.With?.Title ?? "",
            Course = (Contracts.Recipes.V1.Course)e.Course,
            Picks = IngredientPicking.Load(e.Picks),
            // A dish is served with its meal.
            ServeTime = ServeTimes.ToText(e.WithEntryId is null ? e.ServeTime : e.With?.ServeTime),
            // A dish's weight is its own: it may be the roast.
            WeightGrams = e.WeightGrams ?? 0,
            Doneness = (Contracts.Cooking.V1.Doneness)(e.Doneness ?? 0),
            LikedDoneness = liked,
            VotedByMe = e.Votes.Any(v => v.VoterSubject == me),
            CreateTime = Timestamp.FromDateTimeOffset(e.CreatedAt),
            PlaceTime = Timestamp.FromDateTimeOffset(e.PlacedAt),
        };
        if (e.CookAheadOn is { } on)
        {
            entry.CookAhead = new CookAhead { Date = Weeks.ToText(on), StartTime = ServeTimes.ToText(e.CookAheadAt) };
            if (ready.TryGetValue(e.WithEntryId ?? e.Id, out var at)) entry.CookAhead.ReadyTime = Timestamp.FromDateTimeOffset(at);
        }

        var votes = e.Votes.OrderBy(v => v.CreatedAt).ToList();
        entry.VoterNames.AddRange(votes.Select(v => v.Person?.Name ?? v.VoterName));
        entry.VoterIds.AddRange(votes.Select(v => v.PersonId?.ToString() ?? ""));
        entry.EaterIds.AddRange(e.Eaters.Select(x => x.PersonId.ToString()));
        entry.CookPersonIds.AddRange(MealParts.CooksOf(e).Select(x => x.PersonId.ToString()));
        entry.EatingIds.AddRange(eating.PersonIds.Select(p => p.ToString()));
        entry.Warnings.AddRange(warnings);
        if (leftovers is not null) entry.Leftovers.AddRange(leftovers[e.Id]);
        entry.Pizza = PizzaRules.ToContract(e, eating.Servings, entry.Leftovers, settings.Get(MiseSettings.PizzaSize), settings.Inches());
        entry.LeftoverPizzas.AddRange(PizzaRules.Leftovers(e));
        (entry.SavedMealId, entry.MealName, entry.ForChoice) = (e.SavedMealId?.ToString() ?? "", e.MealName, e.ForChoice);
        entry.CookRecipeId = cookFrom?.ToString() ?? "";
        entry.Lines.AddRange(e.Lines.OrderBy(l => l.Position).Select(l => MealLines.ToLine(l)));
        return entry;
    }

    private async Task<DateOnly> ParseWeekAsync(string text, CancellationToken ct, bool writes = false)
    {
        if (!Weeks.TryParse(text, out var date)) throw RpcErrors.Invalid("week_start", "Give the week as a date, YYYY-MM-DD.");
        return Weeks.StartOf(date, writes ? await weekRule.HoldAsync(db, ct) : (await weekRule.ReadAsync(db, ct)).Starts);
    }

    private static Guid ParseId(string id) => Guid.TryParse(id, out var guid) ? guid : throw RpcErrors.NotFound("Meal");

    /// <summary>Foyer's id for whoever is asking, written beside their sign-in.</summary>
    private async Task<Guid?> MyIdAsync(ServerCallContext context) => (await foyer.MeAsync(context.GetHttpContext().User, context.CancellationToken))?.Id;

    private static (string Subject, string Name) Caller(ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var subject = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        var name = user.FindFirstValue("name") ?? user.FindFirstValue("preferred_username") ?? subject;
        return (subject, name.Length > 200 ? name[..200] : name);
    }
}
