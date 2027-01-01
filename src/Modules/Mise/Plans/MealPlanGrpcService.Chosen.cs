using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>Planning a meal with choices, and changing what was chosen (ADR-0017).</summary>
public sealed partial class MealPlanGrpcService
{
    /// <summary>Plans a saved meal that has parts, as <paramref name="request"/> chose or as it usually is.</summary>
    private async Task<PlanSavedMealResponse> PlanChosenAsync(PlanSavedMealRequest request, SavedMealEntity saved, Guid? asked, DateOnly date, IReadOnlyList<Guid> eaterIds, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var meal = (await SavedMealReader.ReadAsync(db, settings, ct, saved.Id)).Single();
        var chosen = request.Chosen?.Clone() ?? ChosenMeals.Usual(meal, settings.Get(MiseSettings.MealTicks), await LastChosenAsync(saved.Id, ct), settings.Get(MiseSettings.PizzaCount), settings.Get(MiseSettings.PizzaSize));
        if (request.Preview) return new PlanSavedMealResponse { Chosen = chosen };
        if (meal.Several is { } several != chosen.Several is not null) throw RpcErrors.Invalid("chosen", meal.Several is null ? $"{meal.Name} is the same for everyone." : $"Say what {PizzaRules.Many(PizzaRules.One(ChosenMeals.EachOf(meal.Several)))} to make.");
        if (chosen.Several is { } making)
        {
            // What they're called, and whether they have a size, is the meal's to say.
            making.Each = meal.Several.Sized ? "" : PizzaRules.One(ChosenMeals.EachOf(meal.Several));
            if (!meal.Several.Sized) making.SizeMm = 0;
            else if (making.SizeMm == 0) making.SizeMm = meal.Several.SizeMm;
        }

        var plan = await PlanOfAsync(chosen, meal, null, ct);
        if (plan.Several is not null && request.ExtraToFreeze > 0) throw RpcErrors.Invalid("extra_to_freeze", "Make more instead, and plan them for a later day.");
        if (request.ExtraToFreeze > 0 && plan.Main?.Recipe is null) throw RpcErrors.Invalid("extra_to_freeze", "Only a recipe you cook can have extra to freeze.");

        var subject = Caller(context).Subject;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await AlreadyAsync(asked, request, date, subject, ct) is { } already) return already;
        var starts = await weekRule.HoldAsync(db, ct);
        var now = clock.GetUtcNow();
        var entry = new MealEntryEntity
        {
            Id = asked ?? Guid.CreateVersion7(), Date = date, Slot = (short)request.Slot, Status = request.AsOption ? Candidate : Planned, ShoppingWeek = Weeks.StartOf(date, starts),
            SavedMealId = saved.Id, MealName = saved.Name, ExtraToFreeze = request.ExtraToFreeze, ServingsOverride = request.Servings > 0 ? request.Servings : null,
            Eaters = [.. eaterIds.Select(p => new MealEntryEaterEntity { PersonId = p })], CreatedBy = subject, CreatedAt = now, PlacedAt = now,
        };
        Put(entry, plan, chosen);
        db.MealEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        await TakeForAsync(entry, ct);
        var dishes = await AddDishesAsync(entry, plan.Dishes, ct);
        await SayOfMadeAsync(entry, chosen, ct);
        // Named eaters leave the other meals in the slot; a freezer meal there gives back what they'd have had.
        await servings.ReconcileFreezerAsync([(entry.Date, entry.Slot)], ct);
        await tx.CommitAsync(ct);
        if (request.AsOption) Notify(Notifications.PlanActivityKind.Suggested, entry.Id, context);

        var response = new PlanSavedMealResponse();
        foreach (var id in dishes.Prepend(entry.Id)) response.Entries.Add(await ContractAsync(await LoadAsync(id, ct), subject, ct));
        return response;
    }

    /// <summary>What an earlier press of the same button planned, when there was one: two at once take turns, and the second finds the first's.</summary>
    private async Task<PlanSavedMealResponse?> AlreadyAsync(Guid? asked, PlanSavedMealRequest request, DateOnly date, string subject, CancellationToken ct)
    {
        if (asked is not { } id) return null;
        await db.TakeTurnAsync($"mise.plan.{id:N}", ct);
        if (await db.MealEntries.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct) is not { } there) return null;
        if (there.Date != date || there.Slot != (short)request.Slot || there.WithEntryId is not null) throw RpcErrors.Invalid("entry_id", "That one's already planned. Plan it again to have it twice.");
        var response = new PlanSavedMealResponse { Already = true };
        foreach (var dish in (await DishesAsync(id, ct)).Select(d => d.Id).Prepend(id)) response.Entries.Add(await ContractAsync(await LoadAsync(dish, ct), subject, ct));
        return response;
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<SetMealEntryChosenResponse> SetMealEntryChosen(SetMealEntryChosenRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id);
        if (request.Chosen is not { } given) throw RpcErrors.Invalid("chosen", "Say what's chosen.");
        await ChangeChosenAsync(id, checkParts: true, _ => Task.FromResult(given.Clone()), ct);

        var subject = Caller(context).Subject;
        var response = new SetMealEntryChosenResponse { Entries = { await ContractAsync(await LoadAsync(id, ct), subject, ct) } };
        foreach (var dish in await DishesAsync(id, ct)) response.Entries.Add(await ContractAsync(await LoadAsync(dish.Id, ct), subject, ct));
        return response;
    }

    /// <summary>Puts <paramref name="choose"/>'s answer, asked while the meal is held, on a planned meal: its recipe, its lines, its several, and the dishes made for them.</summary>
    /// <param name="checkParts">Whether what its saved meal says of each part has to hold.</param>
    private async Task ChangeChosenAsync(Guid id, bool checkParts, Func<MealEntryEntity, Task<MealChosen>> choose, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        _ = await LockAsync(id, ct) ?? throw RpcErrors.NotFound("Meal");
        var entry = await LoadAsync(id, ct);
        if (entry.WithEntryId is not null) throw RpcErrors.FailedPrecondition("It's part of a meal: change that instead.");
        if (entry.PizzaMm is null && entry.MealName.Length == 0) throw RpcErrors.Invalid("chosen", "That meal has nothing to choose.");
        if (entry.Status == Skipped) throw RpcErrors.FailedPrecondition("That meal was skipped.");
        if (entry.Cooked) throw RpcErrors.FailedPrecondition("That meal is already cooked.");
        var chosen = await choose(entry);
        if (chosen.Several is null != entry.PizzaMm is null) throw RpcErrors.Invalid("chosen", entry.PizzaMm is null ? "That meal is the same for everyone." : $"Say what {PizzaRules.Many(PizzaRules.One(entry.Each))} to make.");
        if (chosen.Several is { } several)
        {
            several.Each = entry.Each;
            if (entry.Each.Length > 0) several.SizeMm = 0;
            // One planned before there were parts has its dough and no line for it.
            if (several.Each.Length == 0 && entry.RecipeId is { } dough && !chosen.Lines.Any(l => l.Meal is { Part: MealPartKind.Base, Make: true }))
                chosen.Lines.Insert(0, new Ingredient { Name = entry.Recipe!.Title, Meal = new MealLine { Part = MealPartKind.Base, RecipeId = dough.ToString(), Make = true } });
        }

        var meal = checkParts && entry.SavedMealId is { } of ? (await SavedMealReader.ReadAsync(db, settings, ct, of)).SingleOrDefault() : null;
        var plan = await PlanOfAsync(chosen, meal, entry.RecipeId, ct);
        var newMain = (plan.Main?.Recipe?.Id, plan.Main?.Batch) != (entry.Kind == RecipeKind ? entry.RecipeId : null, entry.FreezerBatchId);
        if (newMain)
        {
            if (await db.CookSessions.AnyAsync(s => s.MealEntryId == id && s.State == CookSessionEntity.Active, ct) || await db.MealEntryParts.AnyAsync(p => p.EntryId == id && p.DoneAt != null, ct))
                throw RpcErrors.FailedPrecondition(entry.PizzaMm is null or 0 ? "It's made or being made already, so it can't be another one." : "The dough is made or being made already, so it can't be another one.");
            if (plan.Main?.Recipe is null && (await LeftoversFromAsync([id], ct))[id].Any()) throw RpcErrors.FailedPrecondition("There are leftovers of it on the plan: take those off first.");
            // Where its early parts were moved to, and what was picked, were the old one's.
            await db.MealEntryParts.Where(p => p.EntryId == id).ExecuteDeleteAsync(ct);
            await PutBackAsync([entry], ct);
            (entry.Picks, entry.WeightGrams, entry.Doneness, entry.PortionsTaken) = (null, null, null, 0);
            if (plan.Main?.Recipe is null) entry.ExtraToFreeze = 0;
        }

        var dishes = await DishesAsync(id, ct);
        List<MealEntryEntity> going = [.. dishes.Where(d => d.ForChoice && !plan.Dishes.Any(p => Is(d, p)))];
        if (going.Count > 0)
        {
            await LeftoversToGoAsync([.. going.Select(d => d.Id)], false, ct);
            await RemoveAsync(going, ct, chosenOff: true);
        }

        db.Pizzas.RemoveRange(entry.Pizzas);
        db.MealLines.RemoveRange(entry.Lines);
        entry.Pizzas.Clear();
        entry.Lines.Clear();
        await db.SaveChangesAsync(ct);
        Put(entry, plan, chosen);
        db.Pizzas.AddRange(entry.Pizzas);
        db.MealLines.AddRange(entry.Lines);
        if (entry.RecipeId is { } now && entry.Recipe?.Id != now) entry.Recipe = await db.Recipes.Include(r => r.Photos).FirstAsync(r => r.Id == now, ct);
        else if (entry.RecipeId is null) entry.Recipe = null;
        foreach (var dish in dishes.Where(d => d.ForChoice && !going.Contains(d))) dish.ServingsOverride = plan.Dishes.First(p => Is(dish, p)).Servings ?? dish.ServingsOverride;
        await db.SaveChangesAsync(ct);
        if (newMain) await TakeForAsync(entry, ct);
        await AddDishesAsync(entry, [.. plan.Dishes.Where(p => !dishes.Any(d => Is(d, p)))], ct);
        var roasts = await SayOfMadeAsync(entry, chosen, ct);
        await servings.ReconcileFreezerAsync([(entry.Date, entry.Slot)], ct);
        var cooking = await cooks.PizzasChangedAsync(entry, ct);
        await tx.CommitAsync(ct);
        await TellCooksAsync(cooking);
        if (newMain) await listeners.WithdrawAsync(Notifications.MealNotices.Part(id));
        if (roasts) await listeners.WithdrawAsync(Notifications.MealNotices.Start(id));
        if (going.Count > 0) await listeners.WithdrawMealsAsync(going.Select(d => d.Id));

        db.ChangeTracker.Clear();

        static bool Is(MealEntryEntity dish, CookedChoice choice) => choice.Recipe is { } recipe ? dish.Kind == RecipeKind && dish.RecipeId == recipe.Id : dish.FreezerBatchId == choice.Batch;
    }

    /// <summary>What was chosen the last time this meal was planned, to begin with again; null the first time, or when a recipe in it has gone.</summary>
    private async Task<MealChosen?> LastChosenAsync(Guid savedMealId, CancellationToken ct)
    {
        var last = await db.MealEntries.AsNoTracking().Where(m => m.SavedMealId == savedMealId && m.WithEntryId == null).OrderByDescending(m => m.CreatedAt).Include(m => m.Lines).Include(m => m.Pizzas).ThenInclude(p => p.Toppings)
            .AsSplitQuery().FirstOrDefaultAsync(ct);
        if (last is null) return null;
        var chosen = ChosenOf(last);
        // What was picked from each recipe goes with it. How it was cooked was for that day's meat.
        var made = await db.MealEntries.AsNoTracking().Where(m => (m.Id == last.Id || (m.WithEntryId == last.Id && m.ForChoice)) && m.RecipeId != null && m.Kind == RecipeKind && m.Picks != null)
            .OrderBy(m => m.Course).ThenBy(m => m.PlacedAt).ThenBy(m => m.Id).Select(m => new { m.RecipeId, m.Picks }).ToListAsync(ct);
        chosen.Made.AddRange(made.DistinctBy(m => m.RecipeId).Select(m => new MadeRecipe { RecipeId = m.RecipeId.ToString(), Picks = IngredientPicking.Load(m.Picks) }));
        return chosen;
    }

    /// <summary>Puts what <see cref="MealChosen.Made"/> says of each recipe on the meal, or on the dish it's made as. What it doesn't say stays as it is. True when how well done one is has changed.</summary>
    private async Task<bool> SayOfMadeAsync(MealEntryEntity meal, MealChosen chosen, CancellationToken ct)
    {
        if (chosen.Made.Count == 0) return false;
        if (chosen.Made.Select(m => m.RecipeId).Distinct(StringComparer.OrdinalIgnoreCase).Count() < chosen.Made.Count) throw RpcErrors.Invalid("chosen", "Say how each recipe is made once.");
        var dishes = await db.MealEntries.Where(m => m.WithEntryId == meal.Id && m.ForChoice).ToListAsync(ct);
        var done = false;
        foreach (var made in chosen.Made)
        {
            var id = Guid.TryParse(made.RecipeId, out var recipe) ? recipe : Guid.Empty;
            if (new[] { meal }.Concat(dishes).FirstOrDefault(m => m.Kind == RecipeKind && m.RecipeId == id && id != Guid.Empty) is not { } entry) throw RpcErrors.Invalid("chosen", "One of those recipes isn't being made for it.");
            if (PicksProblem(made.Picks) is { } problem) throw RpcErrors.Invalid("chosen", problem);
            if (made.Picks is not null) entry.Picks = IngredientPicking.Store(made.Picks);
            if (made.Doneness == Contracts.Cooking.V1.Doneness.Unspecified) continue;
            if (await Cooking.CookPlanSource.LoadAsync(db, id, ct) is not (_, { } guide)) throw RpcErrors.Invalid("chosen", "Only a recipe with a roast guide can be said to be rare or well done.");
            if (!System.Enum.IsDefined(made.Doneness)) throw RpcErrors.Invalid("chosen", "Unknown doneness.");
            if (Cooking.CookPlanner.DonenessError(guide, made.Doneness) is { } wrong) throw RpcErrors.Invalid("chosen", wrong);
            done |= entry.Doneness != (short)made.Doneness;
            entry.Doneness = (short)made.Doneness;
        }

        await db.SaveChangesAsync(ct);
        return done;
    }

    /// <summary>What a planned meal has chosen, as it would be sent.</summary>
    /// <param name="frozen">With what's from the freezer too: for the same meal, as the batch isn't there to have again at another.</param>
    private static MealChosen ChosenOf(MealEntryEntity entry, bool frozen = false)
    {
        var chosen = new MealChosen { Lines = { entry.Lines.Where(l => frozen || l.FreezerBatchId is null).OrderBy(l => l.Position).Select(l => MealLines.ToLine(l)) } };
        if (entry.PizzaMm is not { } size) return chosen;
        chosen.Several = new MealPizza { SizeMm = size, Each = entry.Each };
        chosen.Several.Pizzas.AddRange(entry.Pizzas.OrderBy(p => p.Position).Select(p => new Pizza { Name = p.Name, Count = p.Count, WrittenMm = p.WrittenMm, Toppings = { PizzaRules.ToToppings(p) } }));
        return chosen;
    }

    /// <summary>Checks what was chosen and says what it comes to on the plan.</summary>
    /// <param name="has">The recipe the meal has now: a dough that no longer says what it makes can stay.</param>
    private async Task<ChosenPlan> PlanOfAsync(MealChosen chosen, SavedMeal? meal, Guid? has, CancellationToken ct)
    {
        var lines = chosen.Lines.Concat(chosen.Several?.Pizzas.SelectMany(p => p.Toppings) ?? []).Where(l => l.Meal is not null).ToList();
        List<Guid> ids = [.. lines.Where(l => l.Meal.RecipeId.Length > 0).Select(l => Guid.TryParse(l.Meal.RecipeId, out var id) ? id : Guid.Empty).Distinct()];
        var recipes = await db.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Title, r.Servings, r.Course, r.Bases, r.MakesQuantity, r.MakesUnit })
            .ToDictionaryAsync(r => r.Id, r => new ChosenRecipe(r.Id, r.Title, r.Servings, (Course)r.Course, r.Id == has ? Math.Max(1, r.Bases) : r.Bases, r.MakesQuantity, r.MakesUnit), ct);
        if (recipes.Count < ids.Count) throw RpcErrors.Invalid("chosen", "One of those recipes doesn't exist.");
        List<Guid> frozen = [.. lines.Where(l => l.Meal.FreezerBatchId.Length > 0).Select(l => Guid.TryParse(l.Meal.FreezerBatchId, out var id) ? id : Guid.Empty).Distinct()];
        var batches = await db.FreezerBatches.AsNoTracking().Where(b => frozen.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        if (batches.Count < frozen.Count) throw RpcErrors.Invalid("chosen", "That freezer meal doesn't exist.");
        // One that doesn't say what it's called is called what it is.
        foreach (var line in lines.Where(l => l.Name.Trim().Length == 0))
            line.Name = Guid.TryParse(line.Meal.FreezerBatchId, out var batch) ? batches[batch] : line.Meal.RecipeId.Length > 0 ? recipes[Guid.Parse(line.Meal.RecipeId)].Title : "";
        if (ChosenMeals.Problem(chosen, meal, PartKinds.Words(settings.Get(MiseSettings.PartWords))) is { } problem) throw RpcErrors.Invalid("chosen", problem);
        var (plan, wrong) = ChosenMeals.Plan(chosen, recipes, batches);
        return plan ?? throw RpcErrors.Invalid("chosen", wrong!);
    }

    /// <summary>Puts what was chosen on a meal that has none: what it's made with, its lines and, when it makes several, those. Not its dishes.</summary>
    private void Put(MealEntryEntity entry, ChosenPlan plan, MealChosen chosen)
    {
        var main = plan.Main;
        entry.Kind = main is null ? (short)MealKind.Note : main.Batch is not null ? FreezerKind : RecipeKind;
        (entry.RecipeId, entry.FreezerBatchId) = (main?.Recipe?.Id, main?.Batch);
        var name = entry.MealName.Length > 0 ? entry.MealName : PizzaRules.Title;
        // It's called what was planned; what it's made with is said beneath.
        entry.Title = name;
        entry.Course = (short)Course.Main;
        // Every line is kept, a recipe's too, so what was ticked can be shown again; one that's a dish isn't bought by its line.
        foreach (var (line, n) in chosen.Lines.Select((l, n) => (l, n)))
        {
            var row = MealLines.Fill(new MealLineEntity { Id = Guid.CreateVersion7(), EntryId = entry.Id, Name = "" }, line, n);
            row.FreezerBatchId = Guid.TryParse(line.Meal?.FreezerBatchId, out var batch) ? batch : null;
            entry.Lines.Add(row);
        }

        if (plan.Several is { } several)
        {
            entry.Each = several.Each.Trim();
            SetPizzas(entry, several);
        }
    }

    /// <summary>A planned meal that's from the freezer takes what who's eating needs, as far as the batch goes.</summary>
    private async Task TakeForAsync(MealEntryEntity entry, CancellationToken ct)
    {
        if (entry.Kind != FreezerKind || entry.Status != Planned || entry.FreezerBatchId is not { } id) return;
        var batch = await db.FreezerBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw RpcErrors.Invalid("chosen", "That freezer meal doesn't exist.");
        if (batch.Portions == 0 || entry.ServingsOverride > batch.Portions) throw ShortOf(batch);
        entry.PortionsTaken = Math.Min(await TargetAsync(entry, ct), batch.Portions);
        await TakeFromFreezerAsync(id, entry.PortionsTaken, ct, batch.Name);
        await db.SaveChangesAsync(ct);
    }

    private async Task<IReadOnlyList<Guid>> AddDishesAsync(MealEntryEntity meal, IReadOnlyList<CookedChoice> choices, CancellationToken ct)
    {
        var added = new List<Guid>();
        foreach (var choice in choices)
        {
            var dish = new MealEntryEntity
            {
                Id = Guid.CreateVersion7(), Date = meal.Date, Slot = meal.Slot, Status = meal.Status, ShoppingWeek = meal.ShoppingWeek, CookAheadOn = meal.CookAheadOn, CookAheadAt = meal.CookAheadAt, WithEntryId = meal.Id, ForChoice = true,
                Kind = choice.Batch is null ? RecipeKind : FreezerKind, RecipeId = choice.Recipe?.Id, FreezerBatchId = choice.Batch, Title = choice.Title, Course = (short)choice.Course,
                ServingsOverride = choice.Servings, CreatedBy = meal.CreatedBy, CreatedAt = meal.CreatedAt, PlacedAt = meal.PlacedAt,
            };
            db.MealEntries.Add(dish);
            await db.SaveChangesAsync(ct);
            await TakeForAsync(dish, ct);
            added.Add(dish.Id);
        }

        return added;
    }

    /// <summary>A dish taken off by hand is no longer made for the meal: what was to be made of it is bought, and one that was for everyone isn't had.</summary>
    private async Task DropChoicesAsync(IReadOnlyList<MealEntryEntity> dishes, CancellationToken ct)
    {
        foreach (var dish in dishes.Where(d => d is { ForChoice: true, WithEntryId: not null }))
        {
            await db.MealLines.Where(l => l.EntryId == dish.WithEntryId && ((dish.RecipeId != null && l.RecipeId == dish.RecipeId && l.Make) || (dish.FreezerBatchId != null && l.FreezerBatchId == dish.FreezerBatchId))).ExecuteDeleteAsync(ct);
            if (dish.RecipeId is null) continue;
            await db.PizzaToppings.Where(t => t.RecipeId == dish.RecipeId && t.Make && db.Pizzas.Any(p => p.Id == t.PizzaId && p.EntryId == dish.WithEntryId)).ExecuteUpdateAsync(u => u.SetProperty(t => t.Make, false), ct);
        }
    }
}
