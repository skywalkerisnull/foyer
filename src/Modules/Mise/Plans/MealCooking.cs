using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Data;

namespace Mise.Server.Plans;

/// <summary>
/// Marking a planned meal cooked and putting what was cooked extra into the freezer. Shared by
/// <c>CookMealEntry</c> and a cook session's finish, so both do exactly the same. Neither method saves nor opens
/// a transaction: callers own both.
/// </summary>
public sealed class MealCooking(MiseDbContext db, TimeProvider clock, IZones zones, MealServings servings)
{
    /// <summary>
    /// Marks the entry cooked and, for a recipe meal with <paramref name="freezePortions"/> above 0, adds a freezer
    /// batch of them frozen on <paramref name="frozenOn"/>. Its leftovers later than the fridge keeps them are frozen in the same batch, and those
    /// meals now come from it, unless <paramref name="freezeLater"/> is false. An entry already cooked is left alone: null, no change.
    /// </summary>
    /// <remarks>The entry's <c>Recipe</c> should be loaded, so the batch is named after the recipe's current title.</remarks>
    public async Task<FreezerBatchEntity?> MarkCookedAsync(MealEntryEntity entry, int freezePortions, DateOnly frozenOn, CancellationToken ct, bool freezeLater = true)
    {
        if (entry.Cooked) return null;
        entry.Cooked = true;
        // The rest of a pick-and-mix meal was had with it.
        foreach (var dish in await db.MealEntries.Include(m => m.Recipe)
                     .Where(m => m.WithEntryId == entry.Id && m.Status == (short)MealEntryStatus.Planned && !m.Cooked).ToListAsync(ct))
        {
            await MarkCookedAsync(dish, dish.ExtraToFreeze, frozenOn, ct, freezeLater);
        }

        // Any planned meal can be had; only cooking a recipe with extra makes a freezer batch.
        if (entry.Kind != (short)MealKind.Recipe && entry.PizzaMm is null) return null;
        // Worked out before anything is changed: it reads what's saved.
        var later = freezeLater ? (await servings.LaterAsync([entry.Id], ct))[entry.Id].Where(m => m is { PastFridge: true, Had: false, Portions: > 0 }).ToList() : [];
        if (freezePortions <= 0 && later.Count == 0) return null;
        var batch = await FreezeAsync(entry.PizzaMm is null && entry.Recipe is not null ? entry.Recipe.Title : PizzaRules.TitleOf(entry), entry.RecipeId, Math.Max(freezePortions, 0), frozenOn, ct);
        foreach (var meal in later)
        {
            var frozen = await db.MealEntries.FirstAsync(m => m.Id == meal.EntryId, ct);
            (frozen.Kind, frozen.LeftoversOfEntryId, frozen.LeftoversOf) = ((short)MealKind.Freezer, null, null);
            (frozen.FreezerBatchId, frozen.FreezerBatch, frozen.PortionsTaken, frozen.Title) = (batch.Id, batch, meal.Portions, batch.Name);
            if (meal.Pizzas is not null) await FreezePizzasAsync(entry, frozen, meal.Portions, ct);
        }

        // Bought for with this meal, as they were while they were its leftovers.
        entry.ExtraToFreeze = Math.Min(100, entry.ExtraToFreeze + later.Sum(m => m.Portions));
        return batch;
    }

    /// <summary>It's cooked at home: a recipe, one from the freezer, or what's made for a meal that's only a name.</summary>
    public static bool IsCooked(MealEntryEntity entry) => !entry.FreezerCook && entry.Kind is (short)MealKind.Recipe or (short)MealKind.Freezer or (short)MealKind.Note;

    /// <summary>
    /// The day it was really cooked, which how long it keeps counts from (ADR-0019): <paramref name="day"/> when that's before it's eaten, else its own. Saved, as <see cref="MarkCookedAsync"/> reads it.
    /// </summary>
    public async Task SetCookedOnAsync(MealEntryEntity entry, DateOnly day, CancellationToken ct)
    {
        var on = CookAheads.ReallyCooked(entry.Date, day);
        if (entry.CookAheadOn == on) return;
        var now = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home);
        var at = on is null ? (TimeOnly?)null : entry.CookAheadAt ?? new TimeOnly(now.Hour, now.Minute);
        foreach (var made in (await db.MealEntries.Where(m => m.WithEntryId == entry.Id && !m.Cooked).ToListAsync(ct)).Prepend(entry)) (made.CookAheadOn, made.CookAheadAt) = (on, at);
        await db.SaveChangesAsync(ct);
    }

    // Its toppings go with it, as it isn't that meal's leftovers any more; and it's so many pizzas, however many eat them.
    private async Task FreezePizzasAsync(MealEntryEntity entry, MealEntryEntity frozen, int count, CancellationToken ct)
    {
        frozen.ServingsOverride = count;
        var made = await db.Pizzas.AsNoTracking().Include(p => p.Toppings).Where(p => p.EntryId == entry.Id).OrderBy(p => p.Position).ToListAsync(ct);
        foreach (var row in await db.Pizzas.Include(p => p.Toppings).Where(p => p.EntryId == frozen.Id).ToListAsync(ct))
        {
            var toppings = made.Where(p => row.NameKey.Length == 0 || p.NameKey == row.NameKey).SelectMany(p => PizzaRules.ToToppings(p));
            row.Toppings = [.. PizzaRules.ToEntity(row.Name, row.Count, toppings, row.WrittenMm, row.WrittenMm, row.Position, row.CreatedAt).Toppings];
        }
    }

    /// <summary>
    /// The recipe cooking a meal cooks: a recipe meal's own; for a freezer meal, the recipe its batch says finishes it
    /// (<c>FreezerBatch</c> should be loaded); else null, nothing to cook.
    /// </summary>
    public static Guid? RecipeToCook(MealEntryEntity entry) => entry.Kind switch
    {
        (short)MealKind.Recipe => entry.RecipeId,
        (short)MealKind.Freezer => entry.FreezerBatch?.FinishRecipeId,
        _ => null,
    };

    /// <summary>For meals that are only a name ("Burgers"), the recipe each is cooked from: its first dish still to cook, the others with it. None for one with nothing to cook.</summary>
    public async Task<IReadOnlyDictionary<Guid, Guid?>> CookFromAsync(IReadOnlyCollection<Guid> meals, CancellationToken ct) => meals.Count == 0 ? new Dictionary<Guid, Guid?>()
        : (await db.MealEntries.AsNoTracking().Where(m => m.WithEntryId != null && meals.Contains(m.WithEntryId.Value) && m.Kind == (short)MealKind.Recipe && m.RecipeId != null && !m.Cooked && m.Status != (short)MealEntryStatus.Skipped)
            .OrderBy(m => m.Course == (short)Contracts.Recipes.V1.Course.Main ? 0 : 1).ThenBy(m => m.PlacedAt).ThenBy(m => m.Id).Select(m => new { Meal = m.WithEntryId!.Value, m.RecipeId }).ToListAsync(ct))
            .GroupBy(m => m.Meal).ToDictionary(g => g.Key, g => g.First().RecipeId);

    /// <summary>Adds a new freezer batch (tracked, not saved).</summary>
    public Task<FreezerBatchEntity> FreezeAsync(string name, Guid? recipeId, int portions, DateOnly frozenOn, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var batch = new FreezerBatchEntity
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            RecipeId = recipeId,
            Portions = portions,
            FrozenOn = frozenOn,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.FreezerBatches.Add(batch);
        return Task.FromResult(batch);
    }
}
