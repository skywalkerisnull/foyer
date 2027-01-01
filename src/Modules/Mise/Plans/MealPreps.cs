using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.Server.Plans;

/// <summary>A planned meal's cooking on the clock.</summary>
/// <param name="Start">When it starts on the day it's ready.</param>
/// <param name="Weighed">False when a roast in it has no weight yet, so its times are a guess.</param>
public sealed record MealOnClock(CookPlan Plan, Recipe Recipe, RoastProfile? Profile, DateTimeOffset Start, DateTimeOffset Ready, bool Weighed);

/// <summary>Meals cooked ahead of the day they're eaten (ADR-0019): when each is ready, the card on the day it's cooked, and where two want the oven at different heats.</summary>
public sealed class MealPreps(MiseDbContext db, TimeProvider clock, IZones zones, ISettings settings, MealServings servings, MealCooking cooking)
{
    private const short Planned = (short)MealEntryStatus.Planned;

    /// <summary>A roast nobody has weighed yet: near enough to say about when.</summary>
    private const int UnweighedGrams = 2000;

    private IQueryable<MealEntryEntity> Meals => db.MealEntries.AsNoTracking().Include(m => m.Recipe).Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines)
        .Include(m => m.FreezerBatch).ThenInclude(b => b!.FinishRecipe).Include(m => m.Eaters).AsSplitQuery();

    public DateTimeOffset StartOf(MealEntryEntity meal) => ServeTimes.At(meal.CookAheadOn!.Value, meal.CookAheadAt!.Value, zones.Home).ToUniversalTime();

    /// <summary>When each of these meals, of those that are cooked ahead and not cooked yet, is ready. One that can't be worked out is left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var ready = new Dictionary<Guid, DateTimeOffset>();
        if (ids.Count == 0) return ready;
        foreach (var meal in await Meals.Where(m => ids.Contains(m.Id) && m.CookAheadOn != null && !m.Cooked && m.Status == Planned).ToListAsync(ct))
            if (await OnClockAsync(meal, null, ct) is { } laid) ready[meal.Id] = laid.Ready;
        return ready;
    }

    /// <summary>
    /// The meal with its dishes on the clock: started when it's cooked ahead for, else ready at <paramref name="serve"/>. Null when there's nothing to cook or it can't be worked out.
    /// </summary>
    public async Task<MealOnClock?> OnClockAsync(MealEntryEntity meal, DateTimeOffset? serve, CancellationToken ct)
    {
        if (await CookPlanSource.OwnAsync(db, cooking, meal, ct) is not { } own || (meal.Kind == (short)MealKind.Note ? own.RecipeId : MealCooking.RecipeToCook(meal)) is not { } toCook
            || await CookPlanSource.LoadAsync(db, toCook, ct) is not var (recipe, profile)) return null;
        var ahead = meal.CookAheadOn is not null;
        if (ahead) recipe = CookedAhead.Of(recipe);
        var liked = await RoastsLiked.ForAsync(db, settings, meal.Id, null, ct);
        var (grams, doneness) = CookPlanSource.RoastOr(0, Doneness.Unspecified, own, recipe, profile, liked);
        var weighed = grams > 0 || !CookPlanner.NeedsWeight(recipe);
        if (!weighed) grams = UnweighedGrams;
        var eating = await EatingAsync(meal, ct);
        var cookedFor = own == meal ? Math.Clamp(eating + meal.ExtraToFreeze + (await servings.LaterAsync([meal.Id], ct))[meal.Id].Sum(m => m.Servings), 1, 100)
            : await CookPlanSource.DishServingsAsync(servings, own, eating, ct);
        // Any time does to measure how long it takes: its waits are behind it.
        var from = ahead ? StartOf(meal) : serve;
        if (from is not { } at) return null;
        var input = new CookPlanInput(recipe, profile, cookedFor, grams, doneness, at, null, clock.GetUtcNow(), IngredientPicking.Load(own.Picks))
        {
            Heats = HeatingUp.Of(settings), Days = MealParts.Days(settings, zones.Home, null) with { AsPlanned = true },
        };
        input = PizzaCook.Of(input, MealToCook.Of(meal, eating));
        if (CookPlanner.Validate(input).Count > 0) return null;
        var (dishes, _) = await CookPlanSource.DishesAsync(db, servings, meal.Id, liked, ct, null, own == meal ? null : own.Id);
        CookPlan Laid(DateTimeOffset ready)
        {
            var main = input with { ServeTime = ready };
            return CookPlanner.Together(main, [.. dishes.Select(d => CookPlanSource.Input(main, ahead ? d with { Recipe = CookedAhead.Of(d.Recipe) } : d, eating))]);
        }

        var plan = Laid(at);
        var takes = plan.ServeTime.ToDateTimeOffset() - LastStart(plan);
        if (!ahead) return new MealOnClock(plan, input.Recipe, profile, at - takes, at, weighed);
        return new MealOnClock(Laid(at + takes), input.Recipe, profile, at, at + takes, weighed);
    }

    /// <summary>When the cooking on the day it's ready starts: not its parts days before.</summary>
    private static DateTimeOffset LastStart(CookPlan plan) => (plan.Parts.Count == 0 ? plan.StartTime : plan.Parts[^1].StartTime).ToDateTimeOffset();

    private async Task<int> EatingAsync(MealEntryEntity meal, CancellationToken ct)
    {
        var eating = (await servings.ResolveAsync([meal], ct))[meal.Id];
        return meal.Kind == (short)MealKind.Freezer ? MealServings.FinishServings(meal, eating) : MealServings.ServingsOf(meal, eating);
    }

    /// <summary>What's cooked ahead on these days, and what wants an appliance at two heats at once on them.</summary>
    public async Task<(IReadOnlyList<MealPrep> Preps, IReadOnlyList<PrepClash> Clashes)> BetweenAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var ahead = await Meals.Where(m => m.CookAheadOn >= from && m.CookAheadOn <= to && m.WithEntryId == null && m.Status == Planned).ToListAsync(ct);
        if (ahead.Count == 0) return ([], []);
        var laid = new List<(MealEntryEntity Meal, MealOnClock Clock)>();
        var preps = new List<MealPrep>();
        foreach (var meal in ahead)
        {
            var onClock = await OnClockAsync(meal, null, ct);
            if (onClock is not null && !meal.Cooked) laid.Add((meal, onClock));
            preps.Add(await ContractAsync(meal, onClock, ct));
        }

        // The day's own meals count where somebody said when they're served.
        var days = laid.Select(l => l.Meal.CookAheadOn!.Value).Distinct().ToList();
        var own = days.Count == 0 ? [] : await Meals.Where(m => days.Contains(m.Date) && m.CookAheadOn == null && m.ServeTime != null && m.WithEntryId == null && m.Status == Planned && !m.Cooked && m.Kind != (short)MealKind.Leftovers).ToListAsync(ct);
        foreach (var meal in own)
            if (await OnClockAsync(meal, ServeTimes.At(meal.Date, meal.ServeTime!.Value, zones.Home).ToUniversalTime(), ct) is { Weighed: true } onClock) laid.Add((meal, onClock));

        var clashes = new List<PrepClash>();
        foreach (var day in days.Order())
        {
            List<HeatWanted> wanted = [.. laid.Where(l => l.Meal.CookedOn == day).OrderBy(l => l.Clock.Start).SelectMany(l => Wanted(l.Meal, l.Clock))];
            foreach (var clash in CookedAhead.Clashes(wanted))
                clashes.Add(new PrepClash { Date = Weeks.ToText(day), Message = CookedAhead.Words(clash, zones.Home), EntryIds = { clash.First.Meal.ToString(), clash.Second.Meal.ToString() } });
        }

        return ([.. preps.OrderBy(p => p.StartTime).ThenBy(p => p.Title, StringComparer.Ordinal)], clashes);
    }

    private static IEnumerable<HeatWanted> Wanted(MealEntryEntity meal, MealOnClock onClock) => CookPlanner.InUse(onClock.Plan, onClock.Profile, onClock.Recipe.Title)
        // Its early parts are on other days.
        .Where(u => u.Celsius > 0 && u.To > onClock.Start).Select(u => new HeatWanted(meal.Id, meal.CookAheadOn is not null, u.Dish, u.Appliance, u.Celsius, u.From, u.To));

    private async Task<MealPrep> ContractAsync(MealEntryEntity meal, MealOnClock? onClock, CancellationToken ct)
    {
        var dishes = await db.MealEntries.AsNoTracking().Include(m => m.Recipe).Where(m => m.WithEntryId == meal.Id && m.Kind == (short)MealKind.Recipe && m.Status == Planned)
            .OrderBy(m => m.Course).ThenBy(m => m.PlacedAt).ThenBy(m => m.Id).ToListAsync(ct);
        List<Guid> made = [meal.Id, .. dishes.Select(d => d.Id)];
        var later = (await servings.LaterAsync(made, ct)).SelectMany(l => l).OrderBy(l => l.Date).ToList();
        var slots = later.Count == 0 ? [] : await db.MealEntries.AsNoTracking().Where(m => later.Select(l => l.EntryId).Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Slot, ct);
        var cookedFor = onClock?.Plan.Servings ?? 0;
        var prep = new MealPrep
        {
            EntryId = meal.Id.ToString(), Title = onClock is not null && meal.Kind == (short)MealKind.Freezer ? onClock.Recipe.Title : PizzaRules.TitleOf(meal), Date = Weeks.ToText(meal.CookAheadOn!.Value), StartTime = Timestamp.FromDateTimeOffset(StartOf(meal)),
            ReadyTime = onClock is { Weighed: true } && !meal.Cooked ? Timestamp.FromDateTimeOffset(onClock.Ready) : null, Servings = cookedFor, ExtraToFreeze = meal.ExtraToFreeze, Cooked = meal.Cooked,
            RecipeId = onClock?.Recipe.Id ?? meal.RecipeId?.ToString() ?? "", Equipment = onClock?.Recipe.ShownEquipment ?? Contracts.Recipes.V1.Equipment.Unspecified,
            Makes = onClock is not null && meal.PizzaMm is null ? MakesText.Count(onClock.Recipe, (double)Batches.Servings(onClock.Recipe, cookedFor) / Math.Max(onClock.Recipe.Servings, 1)) ?? "" : "",
        };
        prep.Eaten.Add(new MealDay { Date = Weeks.ToText(meal.Date), Slot = (MealSlot)meal.Slot });
        prep.Eaten.AddRange(later.Select(l => new MealDay { Date = Weeks.ToText(l.Date), Slot = (MealSlot)slots[l.EntryId] }).Where(d => !prep.Eaten.Contains(d)).Distinct());
        prep.Dishes.AddRange(dishes.Where(d => d.RecipeId?.ToString() != prep.RecipeId).Select(d => d.Recipe?.Title ?? d.Title));
        return prep;
    }
}
