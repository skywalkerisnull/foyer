using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models.Solids;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Solids)]
internal sealed class PlanGrpcService(Records records, FoodBook book, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, IFeatures features) : PlanService.PlanServiceBase
{
    private const int Most = 20;
    // Which of PostgreSQL's locks is the plan's: any number nothing else uses.
    private const int Lock = 0x504C414E;

    public override async Task<ListPlannedMealsResponse> ListPlannedMeals(ListPlannedMealsRequest request, ServerCallContext context)
    {
        var (first, last) = Days.Range(request.First, request.Last);
        return new() { PlannedMeals = { await ReadAsync(first, last, context.CancellationToken) } };
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    public override async Task<SetPlannedMealResponse> SetPlannedMeal(SetPlannedMealRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.PlannedMeal ?? new(), context.CancellationToken);
        var problems = new Problems();
        var date = problems.Day(sent.Date, "date");
        problems.Unless(sent.MealOfDay.ToStored() is not null, "meal_of_day", "Choose a meal of the day.");
        problems.Unless(sent.Items.All(i => i.HasFoodId != i.HasMealId), "items", "Each is a food or a meal.");
        var wanted = sent.Items.Select(i => (Food: i.HasFoodId ? (int?)i.FoodId : null, Meal: i.HasMealId ? (int?)i.MealId : null)).ToList();
        problems.Unless(wanted.Distinct().Count() == wanted.Count, "items", "Each can be there once.");
        problems.Unless(wanted.Count <= Most, "items", $"Choose {Most} or fewer.");
        var changed = false;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        await using (var held = await db.Database.BeginTransactionAsync(ct))
        {
            var meal = sent.MealOfDay.ToStored() ?? MealType.Snack;
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Lock}, {date.DayNumber * 4 + (int)meal})", ct);
            var children = await AlsoFor.ReadAsync(db, request.AlsoFor, ct);
            problems.Unless(children.Count == 1 || wanted.Count > 0, AlsoFor.Field, "Choose something to plan for them.");
            var planned = new List<Change>();
            foreach (var child in children)
            {
                using var whose = WhoseRecords.Of(child.Id);
                var rows = await db.FoodPlans.Where(p => p.PlanDate == date && p.MealType == meal).OrderBy(p => p.Id).ToListAsync(ct);
                var (own, added) = (child == children[0], wanted.Except(rows.Select(r => (Food: r.FoodId, Meal: r.MealId))).ToList());
                var (foods, meals) = (added.Select(a => a.Food).OfType<int>().ToList(), added.Select(a => a.Meal).OfType<int>().ToList());
                problems.Unless(await db.SolidFoods.CountAsync(f => foods.Contains(f.Id), ct) == foods.Count && await db.Meals.CountAsync(m => meals.Contains(m.Id), ct) == meals.Count,
                    own ? "items" : AlsoFor.Field, own ? "Choose from the foods and meals there are." : "Something in it has been deleted, so it can't be planned for anyone else.");
                problems.Unless(own || rows.Count + added.Count <= Most, AlsoFor.Field, $"{child.Name} would have more than {Most} planned for it.");
                // Nobody has looked at what the others had, so none of it is taken off.
                planned.Add(new(child, added, own ? [.. rows.Where(r => !wanted.Contains((r.FoodId, r.MealId)))] : [], own ? Version(rows) : ""));
            }

            problems.ThrowIfAny();
            var mine = planned[0];
            // Sent again after an answer was lost, it's as it was wanted already, and that's no clash.
            if (mine.Any && sent.Version != mine.Version) throw Problems.Changed();
            planned.RemoveAll(c => !c.Any);
            AlsoFor.RefusePutAway(planned.Where(c => c != mine).Select(c => c.Of), features);
            await AskAsync(db, date, planned, children, sent.EvenIfReacted, request.AlsoIfReacted, ct);
            foreach (var change in planned)
            {
                using var whose = WhoseRecords.Of(change.Of.Id);
                foreach (var row in change.Gone) (row.IsDeleted, row.DeletedAt, row.UpdatedAt) = (true, records.Now, records.Now);
                foreach (var (food, of) in change.Added)
                {
                    db.Add(new FoodPlan { FoodId = food, MealId = of, PlanDate = date, MealType = meal, CreatedAt = records.Now });
                    // In the order they were chosen, which is the order of their ids.
                    await db.SaveChangesAsync(ct);
                }

                await db.SaveChangesAsync(ct);
            }

            if (planned.Count > 0) await held.CommitAsync(ct);
            changed = planned.Count > 0;
        }

        if (changed) await changes.NotifyDataChanged();
        return new() { PlannedMeal = (await ReadAsync(date, date, ct)).SingleOrDefault(m => m.MealOfDay == sent.MealOfDay) ?? new() { Date = sent.Date, MealOfDay = sent.MealOfDay } };
    }

    /// <summary>What becomes of one child's meal.</summary>
    private sealed record Change(AlsoFor.Child Of, List<(int? Food, int? Meal)> Added, List<FoodPlan> Gone, string Version)
    {
        public bool Any => Added.Count + Gone.Count > 0;
    }

    /// <summary>About what's new to it only: what was planned already has been asked about, or was there before the reaction, and is marked.</summary>
    private static async Task AskAsync(FeedingContext db, DateOnly date, List<Change> planned, IReadOnlyList<AlsoFor.Child> children, IEnumerable<int> yes, IEnumerable<string> alsoYes, CancellationToken ct)
    {
        var asked = new List<AlsoFor.Asked>();
        foreach (var change in planned.Where(c => c.Added.Count > 0))
        {
            using var whose = WhoseRecords.Of(change.Of.Id);
            var (foods, meals) = (change.Added.Select(a => a.Food).OfType<int>().ToList(), change.Added.Select(a => a.Meal).OfType<int>().ToList());
            var page = await FoodBook.OpenAsync(db, date, ct);
            var with = (await db.Meals.AsNoTracking().Include(m => m.Components).Where(m => meals.Contains(m.Id)).OrderBy(m => m.Name).ToListAsync(ct))
                .Select(m => (m.Name, Foods: m.Components.Select(c => c.FoodId).Where(page.Reacted.Contains).ToList())).Where(m => m.Foods.Count > 0).ToList();
            var (text, about) = page.Question([.. foods, .. with.SelectMany(m => m.Foods)], string.Concat(with.Select(m => $"{m.Name} has {page.Named(m.Foods)} in it. ")));
            asked.Add(new(change.Of, text, about));
        }

        // Named only beside another.
        var mine = asked.SingleOrDefault(a => a.Of == children[0]);
        if (mine is not null && children.Count > 1) mine = mine with { Text = $"{mine.Of.Name}: {mine.Text}" };
        AlsoFor.Ask("items", mine, yes, asked.Where(a => a.Of != children[0]), alsoYes);
    }

    private static string Version(IEnumerable<FoodPlan> rows) => string.Join('-', rows.Select(r => r.Id));

    private async Task<List<PlannedMeal>> ReadAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var foods = await book.OpenAsync(last, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FoodPlans.AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).Include(p => p.Meal!.Components).Where(p => !p.IsDeleted && p.PlanDate >= first && p.PlanDate <= last).OrderBy(p => p.Id).ToListAsync(ct);
        var given = (await db.SolidFoodLogs.Where(l => l.LogDate >= first && l.LogDate <= last).Select(l => new { l.LogDate, l.FoodId }).ToListAsync(ct)).Select(l => (l.LogDate, l.FoodId)).ToHashSet();
        var had = (await db.MealLogs.Where(l => l.LogDate >= first && l.LogDate <= last).Select(l => new { l.LogDate, l.MealId }).ToListAsync(ct)).Select(l => (l.LogDate, l.MealId)).ToHashSet();
        return
        [
            .. rows.GroupBy(p => (p.PlanDate, p.MealType)).OrderBy(g => g.Key.PlanDate).ThenBy(g => (int)g.Key.MealType).Select(g => new PlannedMeal
            {
                Date = g.Key.PlanDate.ToText(), MealOfDay = ((MealType?)g.Key.MealType).ToContract(), Version = Version(g),
                Items = { g.Select(ToContract) },
            }),
        ];

        PlannedItem ToContract(FoodPlan row)
        {
            if (row.MealId is { } meal)
                return new() { MealId = meal, Name = row.Meal!.Name, Deleted = row.Meal.IsDeleted, Given = had.Contains((row.PlanDate, meal)), Reacted = row.Meal.Components.Any(c => foods.Reacted.Contains(c.FoodId)), NamedReacted = !row.Meal.Components.Any(c => foods.Reacted.Contains(c.FoodId)) && (foods.NamedReacted(row.Meal.Name) || row.Meal.Components.Any(c => foods.NamedReacted(c.FoodId))), WithinReacted = row.Meal.Components.Any(c => foods.Within.Contains(c.FoodId)) };
            var food = foods.Find(row.FoodId!.Value)!;
            return new() { FoodId = food.Id, Name = food.Name, Deleted = food.IsDeleted, Given = given.Contains((row.PlanDate, food.Id)), Reacted = foods.Reacted.Contains(food.Id), NamedReacted = foods.NamedReacted(food.Id), WithinReacted = foods.Within.Contains(food.Id) };
        }
    }
}
