using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using MealRow = Feeding.Models.Solids.Meal;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Solids), EveryChilds]
internal sealed class MealGrpcService(Records records, FoodBook book, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes) : Contracts.V1.MealService.MealServiceBase
{
    private const string What = "Meal";

    public override async Task<ListMealsResponse> ListMeals(ListMealsRequest request, ServerCallContext context) =>
        new() { Meals = { (await ReadAsync(null, context.CancellationToken)).Where(m => request.ShowDeleted || !m.Deleted) } };

    public override async Task<GetMealResponse> GetMeal(GetMealRequest request, ServerCallContext context) => new() { Meal = await OneAsync(request.Id, context.CancellationToken) };

    [Authorize(Policy = FeedingPolicies.Food)]
    public override async Task<CreateMealResponse> CreateMeal(CreateMealRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Meal ?? new(), context.CancellationToken);
        var problems = new Problems();
        var id = problems.ClientId(sent.ClientId);
        problems.ThrowIfAny();
        var made = await records.MakeOnceAsync<MealRow>(id, What, Any, async () =>
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = new MealRow { ClientId = id, CreatedAt = records.Now, SortOrder = (await db.Meals.IgnoreQueryFilters([FeedingContext.Deleted]).MaxAsync(m => (int?)m.SortOrder, ct) ?? 0) + 10 };
            await ApplyAsync(db, row, sent, records.Now, ct);
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await changes.NotifyDataChanged();
            return row;
        }, ct);
        return new() { Meal = await OneAsync(made.Id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    public override async Task<UpdateMealResponse> UpdateMeal(UpdateMealRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Meal ?? new(), context.CancellationToken);
        await records.UpdateAsync<MealRow>(sent.Id, sent.UpdateTime, What, Any, async (db, row) =>
        {
            await db.Entry(row).Collection(m => m.Components).LoadAsync(ct);
            await ApplyAsync(db, row, sent, records.Now, ct);
        }, ct);
        return new() { Meal = await OneAsync(sent.Id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    public override async Task<DeleteMealResponse> DeleteMeal(DeleteMealRequest request, ServerCallContext context)
    {
        await records.ChangeAsync<MealRow>(request.Id, What, Any, row =>
        {
            (row.IsDeleted, row.DeletedAt) = (true, records.Now);
            return true;
        }, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    public override async Task<RestoreMealResponse> RestoreMeal(RestoreMealRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await records.ChangeAsync<MealRow>(request.Id, What, Any, async (db, row) =>
        {
            if (!row.IsDeleted) return false;
            var problems = new Problems();
            await UnusedAsync(db, row.Id, row.Name, problems, ct);
            problems.ThrowIfAny();
            (row.IsDeleted, row.DeletedAt) = (false, null);
            return true;
        }, ct, evenDeleted: true);
        return new() { Meal = await OneAsync(request.Id, ct) };
    }

    private static bool Any(MealRow _) => true;

    private async Task<Meal> OneAsync(int id, CancellationToken ct) => (await ReadAsync(id, ct)).SingleOrDefault() ?? throw Problems.NotFound(What);

    private async Task<List<Meal>> ReadAsync(int? id, CancellationToken ct)
    {
        // Which day it is matters only to when a food is due, which isn't asked here.
        var foods = await book.OpenAsync(DateOnly.FromDateTime(records.Now), ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Meals.AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => id == null || m.Id == id)
            .Select(m => new { Meal = m, m.Components, First = m.Logs.Where(l => !l.IsDeleted).Min(l => (DateOnly?)l.LogDate), Last = m.Logs.Where(l => !l.IsDeleted).Max(l => (DateOnly?)l.LogDate), Times = m.Logs.Count(l => !l.IsDeleted) })
            .AsSplitQuery().ToListAsync(ct);
        return [.. rows.OrderBy(r => r.Meal.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Meal.Id).Select(r => new Meal
        {
            Id = r.Meal.Id, Name = r.Meal.Name, Notes = r.Meal.Notes ?? "", Deleted = r.Meal.IsDeleted, UpdateTime = Records.Version(r.Meal).ToTimestamp(), ClientId = r.Meal.ClientId?.ToString() ?? "",
            FirstGiven = r.First?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            LastGiven = r.Last?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", TimesGiven = r.Times, Reacted = r.Components.Any(c => foods.Reacted.Contains(c.FoodId)),
            NamedReacted = !r.Components.Any(c => foods.Reacted.Contains(c.FoodId)) && (foods.NamedReacted(r.Meal.Name) || r.Components.Any(c => foods.NamedReacted(c.FoodId))), WithinReacted = r.Components.Any(c => foods.Within.Contains(c.FoodId)),
            Foods =
            {
                r.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).Select(c => (Row: c, Food: foods.Find(c.FoodId)!))
                    .Select(c => new MealFood { FoodId = c.Row.FoodId, Amount = c.Row.Notes ?? "", Name = c.Food.Name, Allergen = FoodRules.IsAllergen(c.Food), Deleted = c.Food.IsDeleted, Allergens = { foods.AllergensIn([c.Row.FoodId]) } }),
            },
        })];
    }

    private static async Task UnusedAsync(FeedingContext db, int id, string name, Problems problems, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        problems.Unless(!await db.Meals.AnyAsync(m => m.Id != id && m.Name.ToLower() == lower, ct), "name", $"There's already a meal called {name}.");
    }

    private static async Task ApplyAsync(FeedingContext db, MealRow row, Meal sent, DateTime now, CancellationToken ct)
    {
        var (problems, name) = (new Problems(), sent.Name.Trim());
        problems.Unless(name.Length > 0, "name", "Enter a name.");
        problems.Unless(name.Length <= 200, "name", "Use 200 characters or fewer.");
        if (name.Length > 0 && name != row.Name) await UnusedAsync(db, row.Id, name, problems, ct);
        var notes = problems.Notes(sent.Notes, row.Notes, 500);
        var ids = sent.Foods.Select(f => f.FoodId).ToList();
        problems.Unless(ids.Count > 0, "foods", "Choose at least one food.");
        problems.Unless(ids.Distinct().Count() == ids.Count, "foods", "Each food can be in it once.");
        problems.Unless(sent.Foods.All(f => f.Amount.Trim().Length <= 200), "foods", "Use 200 characters or fewer for how much.");
        // One it already had may stay, though it's been deleted since.
        var known = await db.SolidFoods.Where(f => ids.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct);
        problems.Unless(ids.All(id => known.Contains(id) || row.Components.Any(c => c.FoodId == id)), "foods", "Choose from the foods there are.");
        problems.ThrowIfAny();
        var added = ids.Except(row.Components.Select(c => c.FoodId)).ToList();
        if (added.Count > 0) await FoodBook.AskForEachAsync(db, DateOnly.FromDateTime(now), "foods", sent.EvenIfReacted, sent.AlsoIfReacted, _ => (added, "", ""), ct);

        (row.Name, row.Notes) = (name, notes);
        foreach (var gone in row.Components.Where(c => !ids.Contains(c.FoodId)).ToList()) row.Components.Remove(gone);
        foreach (var (food, order) in sent.Foods.Select((f, i) => (f, i)))
        {
            var part = row.Components.FirstOrDefault(c => c.FoodId == food.FoodId);
            if (part is null) row.Components.Add(part = new() { FoodId = food.FoodId });
            (part.Notes, part.SortOrder) = (food.Amount.Trim() is { Length: > 0 } amount ? amount : null, order);
        }
    }
}
