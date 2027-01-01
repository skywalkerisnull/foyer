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
    Notifications.NotificationQueue notices, WeekRule weekRule, Notifications.Listeners listeners, MealParts parts, CookSessionStore cooks, CookSessionNotifier cookNews) : MealPlanService.MealPlanServiceBase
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
        var shopped = await db.ShoppedWeeks.AsNoTracking().FirstOrDefaultAsync(w => w.WeekStart == start, context.CancellationToken);
        if (shopped is not null) week.ShoppedTime = Timestamp.FromDateTimeOffset(shopped.ShoppedAt);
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
            .Include(m => m.LeftoversOf)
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
        var cookFrom = await CookFromAsync(entries, context.CancellationToken);
        return [.. entries.Select(e => WithParts(ToContract(e, me, leftovers, eating[e.Id], warnings[e.Id], liked(e), cookFrom.GetValueOrDefault(e.Id)), early.GetValueOrDefault(e.Id)))];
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
        if (PicksProblem(entry.Picks) is { } picksProblem) errors["picks"] = picksProblem;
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
            Id = Guid.CreateVersion7(),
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
            (entity.Date, entity.Slot, entity.ShoppingWeek) = (main.Date, main.Slot, Weeks.StartOf(main.Date, starts));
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
            if (LeftoversRules.CheckSource(LeftoversRules.KindOf(source), (MealEntryStatus)source.Status, source.Date, date, settings.Get(MiseSettings.LeftoversLatest)) is { } problem)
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
        await tx.CommitAsync(ct);
        if (status == Candidate) Notify(Notifications.PlanActivityKind.Suggested, entity.Id, context);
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
        if (PicksProblem(request.Picks) is { } picksProblem) errors["picks"] = picksProblem;
        else if (request.Picks is not null && !isRecipe) errors["picks"] = NotPickable;
        var eaterIds = await EaterIdsAsync(request.EaterIds, errors, ct);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        var now = clock.GetUtcNow();
        var subject = Caller(context).Subject;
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
            CreatedAt = now,
            PlacedAt = now,
        };

        var entities = new List<MealEntryEntity>();
        var cooking = BatchCooking.Unspecified;
        if (isRecipe)
        {
            var recipe = await db.Recipes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recipeId, ct)
                ?? throw RpcErrors.Invalid("recipe_id", "That recipe doesn't exist.");
            var cookOnce = request.Cooking == BatchCooking.CookOnce || (request.Cooking == BatchCooking.Unspecified && recipe.Batchable);
            cooking = cookOnce ? BatchCooking.CookOnce : BatchCooking.EachTime;
            if (cookOnce && MealBatches.CookOnceProblem(ordered, settings.Get(MiseSettings.LeftoversLatest)) is { } problem) throw RpcErrors.Invalid("days", problem);

            MealEntryEntity? cooked = null;
            foreach (var day in MealBatches.Plan(MealKind.Recipe, cookOnce, ordered, settings.Get(MiseSettings.FridgeDays)))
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
        await tx.CommitAsync(ct);
        if (request.AsOption) Notify(Notifications.PlanActivityKind.Suggested, entities[0].Id, context);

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
        await tx.CommitAsync(ct);
        await TellCooksAsync(ended);
        await listeners.WithdrawMealsAsync(going.Select(m => m.Id));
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

        await db.SaveChangesAsync(context.CancellationToken);
        // A vote cast is news; one withdrawn isn't.
        if (existing is null) Notify(Notifications.PlanActivityKind.Voted, entry.Id, context);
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
                : LeftoversRules.CheckSource(LeftoversRules.KindOf(source), (MealEntryStatus)source.Status, source.Date, entry.Date, settings.Get(MiseSettings.LeftoversLatest));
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
        await tx.CommitAsync(context.CancellationToken);
        Notify(Notifications.PlanActivityKind.Chosen, entry.Id, context);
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
        await cooking.MarkCookedAsync(entry, entry.ExtraToFreeze, entry.Date, ct);

        await db.SaveChangesAsync(ct);
        var ended = await cooks.EndRestingAsync([entry.Id], ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(ended);
        await listeners.WithdrawMealsAsync(cooked);
        return new CookMealEntryResponse { Entry = await ContractAsync(entry, Caller(context).Subject, ct) };
    }

    public override async Task<GetShoppingListResponse> GetShoppingList(GetShoppingListRequest request, ServerCallContext context) =>
        new() { ShoppingList = await ShoppingListAsync(await ParseWeekAsync(request.WeekStart, context.CancellationToken), context) };

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<SendToColesResponse> SendToColes(SendToColesRequest request, ServerCallContext context)
    {
        if (!coles.Value.Enabled) throw RpcErrors.FailedPrecondition("The Coles integration is turned off.");
        var ct = context.CancellationToken;
        // One send at a time, so two parents pressing at once don't both send the same packs.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var start = await ParseWeekAsync(request.WeekStart, ct, writes: true);
        await db.TakeTurnAsync("mise.coles-send", ct);
        if (request.Again) await db.ColesSends.Where(s => s.WeekStart == start).ExecuteDeleteAsync(ct);

        var trolley = (await ShoppingListAsync(start, context)).ColesTrolley;
        if (trolley.Lines.Count == 0)
            throw RpcErrors.FailedPrecondition(trolley.Sent.Count > 0 ? "It's all been sent to Coles already." : "There's nothing to send to Coles yet.");

        var now = clock.GetUtcNow();
        var by = Caller(context).Subject;
        // Added to what the list says was sent: read in this turn, and nobody else sends until it ends.
        var sent = trolley.Sent.ToDictionary(s => s.Stockcode, s => s.Quantity, StringComparer.Ordinal);
        await db.UpsertAllAsync(trolley.Lines.Select(l => new ColesSendEntity
        {
            WeekStart = start, Stockcode = l.Stockcode, Name = l.Name, Quantity = sent.GetValueOrDefault(l.Stockcode) + l.Quantity, SentBy = by, SentAt = now,
        }), ct);

        await tx.CommitAsync(ct);
        return new SendToColesResponse { Url = ColesTrolleyLink.Url(trolley.Lines, coles.Value.PartnerHost), Lines = { trolley.Lines } };
    }

    private async Task<ShoppingList> ShoppingListAsync(DateOnly start, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        // By the week each meal is bought for, not its date: a meal moved out of a shopped week stays here.
        // And a later week's meals whose first steps are in this one: this list buys what those steps use.
        var ahead = start.AddDays(6 + LongWait.DaysAhead);
        var meals = await db.MealEntries.AsNoTracking()
            .Where(m => m.Status == Planned && (m.ShoppingWeek == start || (m.ShoppingWeek > start && m.Date <= ahead
                && db.Recipes.Any(r => (r.Id == m.RecipeId || r.Id == m.FreezerBatch!.FinishRecipeId) && r.Steps.Any(s => s.TimingKind == (short)Contracts.Recipes.V1.StepTimingKind.LongWait)))))
            .Include(m => m.Recipe!).ThenInclude(r => r.Ingredients)
            .Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines)
            // A freezer meal's finishing recipe is bought for.
            .Include(m => m.FreezerBatch).ThenInclude(b => b!.FinishRecipe).ThenInclude(r => r!.Ingredients)
            .Include(m => m.TakeawayPlace)
            .Include(m => m.LeftoversOf)
            .Include(m => m.With).ThenInclude(w => w!.Cooks)
            .Include(m => m.Eaters)
            .Include(m => m.Cooks)
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.PlacedAt).ThenBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .AsSplitQuery()
            .ToListAsync(ct);
        var starts = (await weekRule.ReadAsync(db, ct)).Starts;
        var neededOn = (await parts.ForAsync(meals, ct)).ToDictionary(p => p.Key, p => parts.NeededOn(p.Value));
        DateOnly WeekFor(MealEntryEntity m, int line) =>
            neededOn.GetValueOrDefault(m.Id)?.TryGetValue(line, out var day) == true && Weeks.StartOf(day, starts) is var week && week < m.ShoppingWeek ? week : m.ShoppingWeek;
        meals.RemoveAll(m => m.ShoppingWeek != start && !(neededOn.TryGetValue(m.Id, out var on) && on.Keys.Any(line => WeekFor(m, line) == start)));
        var planned = meals.Where(m => BuysItsOwn(m) || (m.Kind == RecipeKind && m.RecipeId != null)).ToList();
        var plannedIds = planned.Select(m => m.Id).ToList();
        // A freezer meal buys only what finishes it, for its servings; never leftovers.
        var finishing = meals.Where(m => m.Kind == FreezerKind && m.FreezerBatch?.FinishRecipe is not null).ToList();
        var leftovers = await db.MealEntries.AsNoTracking().Include(m => m.Pizzas)
            .Where(m => m.Status == Planned && m.Kind == LeftoversKind && m.LeftoversOfEntryId != null && plannedIds.Contains(m.LeftoversOfEntryId.Value))
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.CreatedAt)
            .ToListAsync(ct);
        var eating = await servings.ResolveAsync([.. meals, .. leftovers.Where(l => meals.All(m => m.Id != l.Id))], ct);
        var servingsToBuy = ShoppingSources.ServingsToBuy(start, planned.Concat(finishing).Concat(leftovers).Select(m => new ShoppingCandidate(
            m.Id, BuysItsOwn(m) ? MealKind.Recipe : (MealKind)m.Kind, (MealEntryStatus)m.Status, m.Kind == LeftoversKind ? m.ShoppingWeek : start, m.LeftoversOfEntryId, m.Kind == FreezerKind ? MealServings.FinishServings(m, eating[m.Id]) : eating[m.Id].Servings,
            m.ExtraToFreeze, Finished: m.Kind == FreezerKind && m.FreezerBatch?.FinishRecipe is not null, Pizza: m.PizzaMm is not null)));
        var leftoversOf = leftovers.ToLookup(r => r.LeftoversOfEntryId!.Value,
            r => new LeftoversUse { EntryId = r.Id.ToString(), Date = Weeks.ToText(r.Date), Servings = eating[r.Id].Servings, Pizzas = { PizzaRules.Leftovers(r) } });
        // What's for everyone goes by who's eating it, that day and later: not by the extra of the main that's frozen, nor by the rest of a batch. So one from the freezer has it bought too.
        var linesFor = meals.Where(m => m.Kind != LeftoversKind && m.Lines.Count > 0).ToDictionary(m => m.Id, m => m.PizzaMm is null ? MealServings.LinesFor(m, eating[m.Id]) + leftoversOf[m.Id].Sum(l => l.Servings) : Math.Max(1, m.Pizzas.Sum(p => p.Count)));
        var warnings = await servings.WarningsAsync(meals, eating, ct);
        var ticks = await db.ShoppingChecks.AsNoTracking()
            .Where(c => c.WeekStart == start)
            .ToDictionaryAsync(c => c.ItemKey, c => c.Checked, StringComparer.Ordinal, ct);
        var pantry = await db.PantryItems.AsNoTracking().OrderBy(p => p.Location).ToListAsync(ct);
        var garden = (short)Contracts.Pantry.V1.PantryLocation.Garden;
        var checks = new Pantry.ShoppingChecks(
            pantry.Where(p => p.Location != garden || p.InSeason).Select(p => (p.Name, Pantry.PantryGrpcService.LocationName(p.Location))),
            pantry.Where(p => p.Location == garden && !p.InSeason).Select(p => p.Name),
            Pantry.PantryStaples.Default);

        var links = await db.ProductLinks.AsNoTracking().ToListAsync(ct);
        var products = new Products.ProductChooser(links);

        // A meal with lines of its own, or that makes several, is bought for whatever its kind: sandwiches have no recipe.
        static bool BuysItsOwn(MealEntryEntity m) => m.PizzaMm is not null || (m.Kind != LeftoversKind && m.Kind != FreezerKind && m.Lines.Count > 0);

        IEnumerable<ShoppingListBuilder.PlannedRecipe> ToBuy(MealEntryEntity m)
        {
            if (servingsToBuy.GetValueOrDefault(m.Id) > 0 && (m.Recipe ?? m.FreezerBatch?.FinishRecipe) is { } source)
            {
                var recipe = source.ToContract();
                yield return new ShoppingListBuilder.PlannedRecipe(recipe.Title, recipe.Servings, servingsToBuy[m.Id], recipe.Ingredients, m.Id.ToString(), source.Id,
                    m.Recipe is null ? null : IngredientPicking.Load(m.Picks))
                {
                    Buys = neededOn.ContainsKey(m.Id) ? line => WeekFor(m, line) == start : null, On = m.Date, EarlierOn = neededOn.GetValueOrDefault(m.Id),
                    Scale = m.PizzaMm is { } mm ? (decimal)PizzaAmounts.DoughScale(m.Pizzas.Sum(p => p.Count), mm, source.Bases, source.BaseMm, source.Servings) : null,
                };
            }

            // What's for everyone that isn't a recipe: for each person, or for each of the several made.
            if (m.ShoppingWeek == start && linesFor.GetValueOrDefault(m.Id) is > 0 and var many && m.Lines.Where(l => !l.Make && l.FreezerBatchId is null).OrderBy(l => l.Position).Select(l => MealLines.ToLine(l)).ToList() is { Count: > 0 } lines)
                yield return new ShoppingListBuilder.PlannedRecipe(PizzaRules.TitleOf(m), 1, many, lines, m.Id.ToString()) { On = m.Date };

            // Toppings are for the day itself, whenever the dough is made.
            if (m.PizzaMm is { } size && m.ShoppingWeek == start)
                yield return new ShoppingListBuilder.PlannedRecipe(PizzaRules.TitleOf(m), 1, 1,
                    [.. m.Pizzas.OrderBy(p => p.Position).SelectMany(p => PizzaAmounts.Toppings(PizzaRules.ToToppings(p).Where(t => !MealLines.IsDish(t)), p.WrittenMm, size, p.Count))], m.Id.ToString()) { On = m.Date };
        }

        // A meal nobody is home for buys nothing.
        var items = ShoppingListBuilder.Build(meals.Where(m => servingsToBuy.GetValueOrDefault(m.Id) > 0 || linesFor.GetValueOrDefault(m.Id) > 0).SelectMany(ToBuy), products, Products.ProductPacks.Tablespoon(settings.Get(MiseSettings.Measures)));

        var list = new ShoppingList { WeekStart = Weeks.ToText(start) };
        var me = Caller(context).Subject;
        var liked = await LikedAsync(meals, context.CancellationToken);
        list.Meals.AddRange(meals.Select(m => new ShoppingMeal
        {
            Entry = ToContract(m, me, m.Kind == RecipeKind || m.PizzaMm is not null ? leftoversOf : null, eating[m.Id], warnings[m.Id], liked(m)),
            ServingsToBuy = servingsToBuy.GetValueOrDefault(m.Id),
            EarlyPartOnly = m.ShoppingWeek != start,
        }));
        var shopped = await db.ShoppedWeeks.AsNoTracking().FirstOrDefaultAsync(w => w.WeekStart == start, ct);
        if (shopped is not null)
        {
            list.ShoppedTime = Timestamp.FromDateTimeOffset(shopped.ShoppedAt);
            list.ShoppedVia = (ShoppedVia)shopped.Via;
        }

        foreach (var item in items)
        {
            (item.Check, item.OnHand) = checks.Classify(item.Name);
            item.Answered = ticks.TryGetValue(item.Key, out var ticked);
            item.Checked = item.Answered ? ticked : item.Check == ShoppingItemCheck.OnHand;
            list.Items.Add(item);
        }

        // Whoever does the shopping pushes the list to Coles; others only look.
        if (coles.Value.Enabled && context.GetHttpContext().User.May(MisePolicies.Shopping))
        {
            var sent = await db.ColesSends.AsNoTracking().Where(s => s.WeekStart == start).OrderBy(s => s.Name).ThenBy(s => s.Stockcode)
                .Select(s => new ColesTrolleyLine { Stockcode = s.Stockcode, Name = s.Name, Quantity = s.Quantity }).ToListAsync(ct);
            list.ColesTrolley = ColesTrolleyLink.Build(list.Items, sent, settings.Get(MiseSettings.MostPacks, Whom.Platform));
        }

        return list;
    }

    public override async Task<SetShoppingItemCheckedResponse> SetShoppingItemChecked(SetShoppingItemCheckedRequest request, ServerCallContext context)
    {
        // Sorted, so two people answering for the same items at once lock them in the same order.
        string[] keys = [.. request.Keys.Append(request.Key).Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (keys.Length == 0 || keys.Any(k => k.Length > 200)) throw RpcErrors.Invalid("key", "Name the item to tick off.");
        if (keys.Length > 500) throw RpcErrors.Invalid("keys", "That's too many items at once.");

        // Idempotent, and safe if two people tick the same item at once. Unticking is stored too, so it
        // can override "we have it" when the pantry is running low.
        var isChecked = request.Checked;
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var start = await ParseWeekAsync(request.WeekStart, context.CancellationToken, writes: true);
        var now = clock.GetUtcNow(); // once the week is held: a tick is before a change of the week's first day or after it
        await db.UpsertAllAsync(keys.Select(k => new ShoppingCheckEntity { WeekStart = start, ItemKey = k, Checked = isChecked, CheckedAt = now }), context.CancellationToken, change: c => new { c.Checked, c.CheckedAt });
        await tx.CommitAsync(context.CancellationToken);

        return new SetShoppingItemCheckedResponse();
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
        await tx.CommitAsync(ct);
        await TellCooksAsync(ended);
        await listeners.WithdrawMealsAsync([id, .. dishes.Concat(leftovers).Select(d => d.Id)]);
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
        var items = rows.Where(r => r.WithEntryId is null).Select(r => new PlanItem(r.Id, r.Date, (MealSlot)r.Slot, LeftoversRules.KindOf(r), (MealEntryStatus)r.Status, r.LeftoversOfEntryId)).ToList();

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
        CheckDishLeftovers(rows, plan.Moves, latest);
        if (plan.Moves.Count > 0)
        {
            var byId = rows.ToDictionary(r => r.Id);
            var moving = plan.Moves.Select(m => m.Id).ToList();
            var oldWeeks = plan.Moves.Select(m => byId[m.Id].ShoppingWeek).Distinct().ToList();
            var shopped = (await db.ShoppedWeeks.Where(w => oldWeeks.Contains(w.WeekStart)).Select(w => w.WeekStart).ToListAsync(ct)).ToHashSet();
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
                row.ShoppingWeek = ShoppingWeeks.AfterMove(row.ShoppingWeek, move.Date, shopped.Contains(row.ShoppingWeek),
                    ShoppingWeeks.IsBought((MealKind)row.Kind, (MealEntryStatus)row.Status), starts);
                if (row.Date != move.Date) moved.Add(row.Id);
                if (row.Date < move.Date) putOff.Add(row.Id);
                // A part someone put on a day goes with its meal, at the same time; one that's done stays when it was.
                foreach (var part in movedParts[row.Id].Where(p => p.StartAt is not null && p.DoneAt is null))
                    part.StartAt = DaysLater(part.StartAt!.Value, move.Date.DayNumber - row.Date.DayNumber);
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
            following = await cooks.FollowAsync(rows.Where(r => moving.Contains(r.Id) && r.WithEntryId is null).ToDictionary(r => r.Id, Served), ct);
        }

        await tx.CommitAsync(ct);
        await TellCooksAsync(following);
        foreach (var meal in moved)
        {
            await listeners.WithdrawAsync(Notifications.MealNotices.Start(meal));
            await listeners.WithdrawAsync(Notifications.MealNotices.Part(meal));
        }

        foreach (var meal in putOff) await listeners.WithdrawAsync(Notifications.MealNotices.Thaw(meal));
        return new MoveMealEntryResponse { Entry = await ContractAsync(await LoadAsync(id, ct), Caller(context).Subject, ct) };
    }

    /// <summary>Refuses a move that would leave a dish's leftovers (or a dish that is leftovers) too long after their meal.</summary>
    private static void CheckDishLeftovers(List<MealEntryEntity> rows, IReadOnlyList<Relocation> moves, int latest)
    {
        var byId = rows.ToDictionary(r => r.Id);
        var moved = moves.ToDictionary(m => m.Id, m => m.Date);
        foreach (var row in rows)
        {
            if (row.LeftoversOfEntryId is not { } sourceId || !byId.TryGetValue(sourceId, out var source)) continue;
            if (row.WithEntryId is null && source.WithEntryId is null) continue; // the planner's to check
            if (!moved.ContainsKey(row.Id) && !moved.ContainsKey(sourceId)) continue;
            if (LeftoversRules.CheckSource(LeftoversRules.KindOf(source), (MealEntryStatus)source.Status, moved.GetValueOrDefault(sourceId, source.Date),
                    moved.GetValueOrDefault(row.Id, row.Date), LeftoversRules.OrAsFar(latest, source.Date, row.Date)) is not null)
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
        if (PicksProblem(request.Picks) is { } problem) throw RpcErrors.Invalid("picks", problem);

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
        var following = await cooks.FollowAsync(new Dictionary<Guid, DateTimeOffset> { [entry.Id] = Served(entry) }, ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(following);
        // It's told again if the new time comes round.
        if (changed)
        {
            await listeners.WithdrawAsync(Notifications.MealNotices.Start(entry.Id));
            foreach (var meal in (await DishesAsync(entry.Id, ct)).Select(d => d.Id).Prepend(entry.Id)) await listeners.WithdrawAsync(Notifications.MealNotices.Part(meal));
        }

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
        await tx.CommitAsync(ct);
        await listeners.WithdrawAsync(Notifications.MealNotices.Part(entry.Id));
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
        await tx.CommitAsync(ct);
        await listeners.WithdrawAsync(Notifications.MealNotices.Part(entry.Id));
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

    private DateTimeOffset Served(MealEntryEntity meal) => ServeTimes.At(meal.Date, MealParts.ServedAt(meal, settings), zones.Home);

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
        if (!clearing) await CheckRoastAsync(entry, request.WeightGrams, request.Doneness, ct);

        var was = (entry.WeightGrams, entry.Doneness);
        entry.WeightGrams = clearing ? null : request.WeightGrams;
        entry.Doneness = clearing ? null : (short)request.Doneness;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (was != (entry.WeightGrams, entry.Doneness)) await listeners.WithdrawAsync(Notifications.MealNotices.Start(entry.WithEntryId ?? entry.Id));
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

    /// <summary>Tells the others what the caller did (after the change is committed); never fails the call.</summary>
    private void Notify(Notifications.PlanActivityKind what, Guid entryId, ServerCallContext context)
    {
        var (subject, name) = Caller(context);
        notices.Post(new Notifications.PlanActivity(what, entryId, subject, name, clock.GetUtcNow()));
    }

    private const string NotPickable = "Only a recipe meal has anything to pick from.";

    /// <summary>Why picks can't be taken as given: too many, or a name longer than any line's.</summary>
    private static string? PicksProblem(Contracts.Recipes.V1.IngredientPicks? picks) =>
        picks is null ? null
        : picks.Names.Count > IngredientPicking.MaxPicks ? $"That's a lot: keep it to {IngredientPicking.MaxPicks}."
        : picks.Names.Any(n => n.Trim().Length > 200) ? "Each pick is a line's name, under 200 characters."
        : null;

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

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<SetShoppingListShoppedResponse> SetShoppingListShopped(SetShoppingListShoppedRequest request, ServerCallContext context)
    {
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var start = await ParseWeekAsync(request.WeekStart, context.CancellationToken, writes: true);
        if (!request.Shopped)
        {
            await db.ShoppedWeeks.Where(w => w.WeekStart == start).ExecuteDeleteAsync(context.CancellationToken);
            await tx.CommitAsync(context.CancellationToken);
            return new SetShoppingListShoppedResponse();
        }

        var via = request.Via switch
        {
            ShoppedVia.Unspecified or ShoppedVia.Done => (short)ShoppedVia.Done,
            // The whole Coles integration is behind a feature flag (ADR-0001); refuse its marker when it's off.
            ShoppedVia.Coles when !coles.Value.Enabled => throw RpcErrors.FailedPrecondition("The Coles integration is turned off."),
            ShoppedVia.Coles => (short)ShoppedVia.Coles,
            _ => throw RpcErrors.Invalid("via", "Say how the shopping was done."),
        };
        // Idempotent, and safe if two people press it at once: marking it again keeps when it was first
        // shopped, and only records how (so the Coles extension can mark a week that was done by hand).
        var now = clock.GetUtcNow();
        var by = Caller(context).Subject;
        await db.UpsertAsync(new ShoppedWeekEntity { WeekStart = start, Via = via, ShoppedBy = by, ShoppedAt = now }, context.CancellationToken, change: w => w.Via);
        await tx.CommitAsync(context.CancellationToken);
        return new SetShoppingListShoppedResponse();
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
        await db.MealEntries.Include(m => m.Recipe).ThenInclude(r => r!.Photos).Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines).Include(m => m.FreezerBatch).ThenInclude(b => b!.FinishRecipe).Include(m => m.TakeawayPlace).Include(m => m.LeftoversOf).Include(m => m.With).ThenInclude(w => w!.Cooks)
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
        return WithParts(ToContract(e, me, e.Kind == RecipeKind || e.PizzaMm is not null ? await LeftoversFromAsync([e.Id], ct) : null, eating[e.Id], warnings[e.Id], (await LikedAsync([e], ct))(e), (await CookFromAsync([e], ct)).GetValueOrDefault(e.Id)),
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

    private MealEntry ToContract(MealEntryEntity e, string me, ILookup<Guid, LeftoversUse>? leftovers, Eating eating, IReadOnlyList<FoodWarning> warnings, Contracts.Cooking.V1.Doneness liked, Guid? cookFrom = null)
    {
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
            LeftoversPastFridge = e.LeftoversOf is { } from && LeftoversRules.PastFridge(from.Date, e.Date, settings.Get(MiseSettings.FridgeDays)),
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
            Equipment = (e.Recipe ?? e.FreezerBatch?.FinishRecipe) is { } made ? RecipeEquipment.Shown(made) : Contracts.Recipes.V1.Equipment.Unspecified,
            Photo = e.Recipe?.Main(),
            WithEntryId = e.WithEntryId?.ToString() ?? "",
            WithTitle = e.With?.Title ?? "",
            Course = (Contracts.Recipes.V1.Course)e.Course,
            Picks = IngredientPicking.Load(e.Picks),
            // A dish is served with its meal.
            ServeTime = ServeTimes.ToText(e.WithEntryId is null ? e.ServeTime : e.With?.ServeTime),
            // A dish's weight is its own: it may be the roast.
            WeightGrams = e.WeightGrams ?? 0,
            Doneness = e.WeightGrams is null ? Contracts.Cooking.V1.Doneness.Unspecified : (Contracts.Cooking.V1.Doneness)(e.Doneness ?? 0),
            LikedDoneness = liked,
            VotedByMe = e.Votes.Any(v => v.VoterSubject == me),
            CreateTime = Timestamp.FromDateTimeOffset(e.CreatedAt),
            PlaceTime = Timestamp.FromDateTimeOffset(e.PlacedAt),
        };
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

    private static (string Subject, string Name) Caller(ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var subject = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        var name = user.FindFirstValue("name") ?? user.FindFirstValue("preferred_username") ?? subject;
        return (subject, name.Length > 200 ? name[..200] : name);
    }
}
