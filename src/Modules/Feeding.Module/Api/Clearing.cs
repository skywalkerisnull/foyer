using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>
/// What was deleted long enough ago to be taken away for good, less whatever something that stays still points to: a food that was eaten, or that's in another; a medicine with doses; a feed a measurement
/// was made at. What stays is all that isn't taken away here, so also what was deleted lately and may still be restored.
/// </summary>
internal sealed class Clearing(FeedingContext db, DateTime before, int only = 0)
{
    /// <summary>How long something deleted can still be brought back. Whatever says it takes it from here.</summary>
    public const int Days = 30;
    public static readonly TimeSpan Kept = TimeSpan.FromDays(Days);

    /// <param name="Ids">Those that go.</param>
    /// <param name="Held">How many are as old, but still pointed to.</param>
    public sealed record Kind(Type Of, IReadOnlyList<int> Ids, int Held, Func<CancellationToken, Task<int>> ClearAsync);

    /// <summary>In the order they can be taken away. With <paramref name="hold"/>, nobody can restore one of them or point to it until the transaction ends.</summary>
    public async Task<IReadOnlyList<Kind>> FindAsync(bool hold, CancellationToken ct)
    {
        // Those that are pointed to are held first: whoever is adding something that points to one has it until they're done, and is seen below.
        var foods = await OldAsync<SolidFood>();
        var meals = await OldAsync<Meal>();
        var medicines = await OldAsync<Medicine>();
        var eatenMeals = await OldAsync<MealLog>();
        var feeds = await OldAsync<FeedingEntry>();
        var eaten = await OldAsync<SolidFoodLog>();
        var doses = await OldAsync<MedicationDose>();
        var reactions = await OldAsync<FoodReaction>();
        var plans = await OldAsync<FoodPlan>();
        var measurements = await OldAsync<BaseMeasurement>();
        var sleeps = await OldAsync<SleepSession>();
        var events = await OldAsync<BabyEvent>();

        var feedsGo = Less(feeds, await All<BaseMeasurement>().Where(m => m.FeedingEntryId != null && !measurements.Contains(m.Id)).Select(m => m.FeedingEntryId!.Value).ToListAsync(ct));
        var eatenMealsGo = Less(eatenMeals, await All<SolidFoodLog>().Where(l => l.MealLogId != null && !eaten.Contains(l.Id)).Select(l => l.MealLogId!.Value).ToListAsync(ct));
        var medicinesGo = Less(medicines, await All<MedicationDose>().Where(d => !doses.Contains(d.Id)).Select(d => d.MedicineId).Distinct().ToListAsync(ct));
        // Which child had it, and their own limits, hold nothing back: they go with the medicine, by the foreign key, and stay as long as it does.
        var mealsGo = Less(meals, await All<MealLog>().Where(l => !eatenMealsGo.Contains(l.Id)).Select(l => l.MealId).Distinct().ToListAsync(ct),
            await All<FoodPlan>().Where(p => p.MealId != null && !plans.Contains(p.Id)).Select(p => p.MealId!.Value).Distinct().ToListAsync(ct));
        var foodsGo = Less(foods, await All<SolidFoodLog>().Where(l => !eaten.Contains(l.Id)).Select(l => l.FoodId).Distinct().ToListAsync(ct),
            await All<FoodPlan>().Where(p => p.FoodId != null && !plans.Contains(p.Id)).Select(p => p.FoodId!.Value).Distinct().ToListAsync(ct),
            await All<FoodReaction>().Where(r => !reactions.Contains(r.Id)).SelectMany(r => r.SuspectedFoods.Select(f => f.Id)).Distinct().ToListAsync(ct),
            await db.MealComponents.Where(c => !mealsGo.Contains(c.MealId)).Select(c => c.FoodId).Distinct().ToListAsync(ct));
        // What a food is made from says what a reaction may have been to, so one joined to any that stays, stays, and so do those joined to it.
        var links = await db.SolidFoodHierarchy.AsNoTracking().Select(l => new { l.ParentId, l.ChildId }).ToListAsync(ct);
        for (var were = -1; were != foodsGo.Count;)
        {
            were = foodsGo.Count;
            var go = foodsGo.ToHashSet();
            foodsGo = Less(foodsGo, [.. links.Where(l => !go.Contains(l.ParentId)).Select(l => l.ChildId), .. links.Where(l => !go.Contains(l.ChildId)).Select(l => l.ParentId)]);
        }

        return
        [
            Of<BaseMeasurement>(measurements, measurements), Of<FeedingEntry>(feeds, feedsGo), Of<SleepSession>(sleeps, sleeps), Of<BabyEvent>(events, events),
            Of<MedicationDose>(doses, doses), Of<FoodReaction>(reactions, reactions), Of<SolidFoodLog>(eaten, eaten), Of<MealLog>(eatenMeals, eatenMealsGo),
            Of<FoodPlan>(plans, plans), Of<Meal>(meals, mealsGo), Of<SolidFood>(foods, foodsGo), Of<Medicine>(medicines, medicinesGo),
        ];

        // What the children share is nobody's alone.
        async Task<List<int>> OldAsync<T>() where T : class, IRecord
        {
            var all = await EveryOldAsync<T>();
            if (only == 0 || all.Count == 0) return all;
            return typeof(IOfABaby).IsAssignableFrom(typeof(T)) ? await All<T>().Where(r => all.Contains(r.Id) && EF.Property<int>(r, nameof(IOfABaby.BabyId)) == only).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(ct) : [];
        }

        async Task<List<int>> EveryOldAsync<T>() where T : class, IRecord
        {
            if (!hold) return await All<T>().Where(r => r.IsDeleted && EF.Property<DateTime?>(r, "DeletedAt") < before).Select(r => r.Id).ToListAsync(ct);
            var table = db.Model.FindEntityType(typeof(T))!.GetTableName();
#pragma warning disable EF1002 // The table's name is from the model, never from a request; the time is a parameter.
            return await db.Database.SqlQueryRaw<int>($$"""SELECT "Id" AS "Value" FROM "{{table}}" WHERE "IsDeleted" AND "DeletedAt" < {0} ORDER BY "Id" FOR UPDATE""", before).ToListAsync(ct);
#pragma warning restore EF1002
        }
    }

    private IQueryable<T> All<T>() where T : class => db.Set<T>().AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]);

    private static List<int> Less(List<int> all, params List<int>[] pointedTo)
    {
        var stay = pointedTo.SelectMany(p => p).ToHashSet();
        return [.. all.Where(id => !stay.Contains(id))];
    }

    private Kind Of<T>(List<int> old, List<int> go) where T : class, IRecord =>
        new(typeof(T), go, old.Count - go.Count, ct => go.Count == 0 ? Task.FromResult(0) : db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]).Where(r => go.Contains(r.Id)).ExecuteDeleteAsync(ct));
}
