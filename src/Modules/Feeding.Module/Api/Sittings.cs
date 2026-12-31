using System.Security.Cryptography;
using System.Text;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Solids;
using Feeding.Module.Auth;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>
/// Everything eaten together. Nothing is stored for a sitting: it's the rows with the same time, day and meal, as in today's app. A meal's
/// foods go wherever it goes, so when each food was last had, which reactions are looked at beside, is always so.
/// </summary>
internal sealed partial class ServingGrpcService
{
    private const string Whole = "Sitting";

    /// <param name="Gone">When the row that says this was deleted, if it has been.</param>
    private sealed record Moment(DateTime Time, DateOnly Date, MealType? Meal, DateTime? Gone);

    public override async Task<GetSittingResponse> GetSitting(GetSittingRequest request, ServerCallContext context) => new() { Sitting = await SittingAsync(request.Id, context.CancellationToken) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateSittingResponse> UpdateSitting(UpdateSittingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await ChangeSittingAsync(request.Id, async (db, was) =>
        {
            var before = await SittingAsync(db, request.Id, was, ct);
            var (now, problems) = (records.Now, new Problems());
            problems.Unless(request.Version.Length > 0, "version", "Send the version it was read with.");
            problems.ThrowIfAny();
            if (before.Version != request.Version) throw Problems.Changed();

            var (foods, meals) = (await Foods(db, was, null).ToListAsync(ct), await Meals(db, was, null).ToListAsync(ct));
            var at = problems.Time(request.Time, "time", now, required: true);
            var zone = problems.Zone(request.TimeZone);
            var notes = request.HasNotes ? problems.Notes(request.Notes, before.Notes, 500) : null;
            problems.Unless(Enum.IsDefined(request.MealOfDay), "meal_of_day", "Choose a meal of the day.");

            // What was in it stays, though it's been deleted from the list of foods since. What's added has to be there.
            var (foodIds, mealIds) = (request.FoodIds.ToHashSet(), request.MealIds.ToHashSet());
            var (hadFoods, hadMeals) = (foods.Select(l => l.FoodId).ToHashSet(), meals.Select(l => l.MealId).ToHashSet());
            var moreFoods = await db.SolidFoods.Where(f => foodIds.Contains(f.Id) && !hadFoods.Contains(f.Id)).ToListAsync(ct);
            problems.Unless(moreFoods.Count == foodIds.Except(hadFoods).Count(), "food_ids", "Choose from the foods there are.");
            var moreMeals = await db.Meals.Include(m => m.Components).Where(m => mealIds.Contains(m.Id) && !hadMeals.Contains(m.Id)).ToListAsync(ct);
            problems.Unless(moreMeals.Count == mealIds.Except(hadMeals).Count(), "meal_ids", "Choose from the meals there are.");
            problems.Unless(moreMeals.All(m => m.Components.Count > 0), "meal_ids", "There's nothing in that meal.");
            var added = Called(request.NewFoods, problems);
            problems.Unless(foodIds.Count + mealIds.Count + added.Count > 0, "food_ids", "Choose what was eaten, or delete it.");
            problems.Unless(foodIds.Count + mealIds.Count + added.Count <= Most, "food_ids", $"Choose {Most} or fewer.");
            problems.ThrowIfAny();

            foreach (var food in await NamedAsync(db, added, null, now, ct))
            {
                // Called what one that was in it is called: that one, and not a second.
                if (hadFoods.Contains(food.Id)) foodIds.Add(food.Id);
                else if (!moreFoods.Contains(food)) moreFoods.Add(food);
            }

            var meal = request.MealOfDay.ToStored();
            // As with one serving, the day follows the time only when that's changed.
            var date = at == was.Time ? was.Date : LocalTimes.DayOf(at, zone);
            var moved = at != was.Time || meal != was.Meal;
            foreach (var row in foods)
            {
                var stays = foodIds.Contains(row.FoodId);
                if (stays && !moved && (!request.HasNotes || row.Notes == notes)) continue;
                // What's taken off moves too, so that when it's brought back it's still part of this.
                Move(row);
                if (!stays) (row.IsDeleted, row.DeletedAt) = (true, now);
                else if (request.HasNotes) row.Notes = notes;
                row.UpdatedAt = Records.After(row, now);
            }

            foreach (var row in meals)
            {
                var stays = mealIds.Contains(row.MealId);
                if (stays && !moved && (!request.HasNotes || row.Notes == notes)) continue;
                (row.LoggedAt, row.LogDate, row.MealType) = (at, date, meal);
                foreach (var part in row.ComponentLogs) Move(part);
                if (!stays)
                {
                    (row.IsDeleted, row.DeletedAt) = (true, now);
                    foreach (var part in row.ComponentLogs) (part.IsDeleted, part.DeletedAt) = (true, now);
                }
                else if (request.HasNotes) row.Notes = notes;
                row.UpdatedAt = Records.After(row, now);
            }

            db.AddRange(moreFoods.Select(f => Given(f, null, at, date, meal, notes, now)));
            db.AddRange(moreMeals.Select(m => Given(m, null, at, date, meal, notes, now)));

            void Move(SolidFoodLog row) => (row.LoggedAt, row.LogDate, row.MealType) = (at, date, meal);
        }, ct);
        return new() { Sitting = await SittingAsync(request.Id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteSittingResponse> DeleteSitting(DeleteSittingRequest request, ServerCallContext context)
    {
        await ChangeSittingAsync(request.Id, async (db, was) =>
        {
            // Of one that's gone there's nothing to delete, though others were eaten with it.
            if (was.Gone is not null) throw Problems.NotFound(Whole);
            await SetAsync(db, was, records.Now, context.CancellationToken);
        }, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreSittingResponse> RestoreSitting(RestoreSittingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await ChangeSittingAsync(request.Id, (db, was) => was.Gone is null ? Task.CompletedTask : SetAsync(db, was, null, ct), ct);
        return new() { Sitting = await SittingAsync(request.Id, ct) };
    }

    /// <summary>Deletes all that's there, or brings back all that went at the same moment. A meal's foods go and come with it.</summary>
    private async Task SetAsync(FeedingContext db, Moment was, DateTime? gone, CancellationToken ct)
    {
        foreach (var row in await Foods(db, was, was.Gone).ToListAsync(ct)) (row.IsDeleted, row.DeletedAt, row.UpdatedAt) = (gone is not null, gone, Records.After(row, records.Now));
        foreach (var row in await Meals(db, was, was.Gone).ToListAsync(ct))
        {
            (row.IsDeleted, row.DeletedAt, row.UpdatedAt) = (gone is not null, gone, Records.After(row, records.Now));
            foreach (var part in row.ComponentLogs) (part.IsDeleted, part.DeletedAt) = (gone is not null, gone);
        }
    }

    private async Task ChangeSittingAsync(string id, Func<FeedingContext, Moment, Task> change, CancellationToken ct)
    {
        await using (var db = await contexts.CreateDbContextAsync(ct))
        await using (var held = await db.Database.BeginTransactionAsync(ct))
        {
            await change(db, await HoldAsync(db, id, ct));
            await db.SaveChangesAsync(ct);
            await held.CommitAsync(ct);
        }

        await changes.NotifyDataChanged();
    }

    /// <summary>Holds everything at that time, so that of two changes at once the second sees the first. Meals first, as Records does with one.</summary>
    private static async Task<Moment> HoldAsync(FeedingContext db, string id, CancellationToken ct)
    {
        var at = await MomentAsync(db, id, ct);
        while (true)
        {
            _ = await db.MealLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(l => l.LoggedAt == at.Time && l.BabyId == WhoseRecords.Baby).OrderBy(l => l.Id).ForUpdate().Select(l => l.Id).ToListAsync(ct);
            _ = await db.SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(l => l.LoggedAt == at.Time && l.BabyId == WhoseRecords.Baby).OrderBy(l => l.Id).ForUpdate().Select(l => l.Id).ToListAsync(ct);
            var now = await MomentAsync(db, id, ct);
            if (now == at) return at;
            // It was moved meanwhile, and what's held is what was there before.
            at = now;
        }
    }

    private static async Task<Moment> MomentAsync(FeedingContext db, string id, CancellationToken ct)
    {
        var (isMeal, row) = Parse(id);
        return (isMeal
            ? await db.MealLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(l => l.Id == row).Select(l => new Moment(l.LoggedAt, l.LogDate, l.MealType, l.IsDeleted ? l.DeletedAt : null)).SingleOrDefaultAsync(ct)
            : await db.SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(l => l.Id == row && l.MealLogId == null && l.OfFeedId == null).Select(l => new Moment(l.LoggedAt, l.LogDate, l.MealType, l.IsDeleted ? l.DeletedAt : null)).SingleOrDefaultAsync(ct))
            ?? throw Problems.NotFound(Whole);
    }

    /// <summary>What's there now, or with <paramref name="gone"/> what was deleted at that moment.</summary>
    private static IQueryable<SolidFoodLog> Foods(FeedingContext db, Moment at, DateTime? gone) => db.SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted])
        .Where(l => l.MealLogId == null && l.OfFeedId == null && l.LoggedAt == at.Time && l.LogDate == at.Date && l.MealType == at.Meal && ((gone == null && !l.IsDeleted) || (gone != null && l.IsDeleted && l.DeletedAt == gone)));

    /// <summary>With the foods in each, but not one that was taken out of it before.</summary>
    private static IQueryable<MealLog> Meals(FeedingContext db, Moment at, DateTime? gone) => db.MealLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Include(l => l.ComponentLogs.Where(c => !c.IsDeleted || c.DeletedAt == gone))
        .Where(l => l.LoggedAt == at.Time && l.LogDate == at.Date && l.MealType == at.Meal && ((gone == null && !l.IsDeleted) || (gone != null && l.IsDeleted && l.DeletedAt == gone)));

    private async Task<Sitting> SittingAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await SittingAsync(db, id, await MomentAsync(db, id, ct), ct);
    }

    private static async Task<Sitting> SittingAsync(FeedingContext db, string id, Moment at, CancellationToken ct)
    {
        var all = await ReadAsync(Foods(db, at, null), db.MealLogs.Where(l => l.LoggedAt == at.Time && l.LogDate == at.Date && l.MealType == at.Meal && !l.IsDeleted), ct);
        if (all.Count == 0) throw Problems.NotFound(Whole);
        var version = string.Join(' ', all.OrderBy(s => s.Id, StringComparer.Ordinal).Select(s => $"{s.Id} {s.UpdateTime.Seconds}.{s.UpdateTime.Nanos}"));
        var sitting = new Sitting
        {
            Id = all.Any(s => s.Id == id) ? id : all[0].Id, Version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(version)).AsSpan(0, 16)),
            Time = at.Time.ToTimestamp(), Date = at.Date.ToText(), MealOfDay = at.Meal.ToContract(), Servings = { all },
        };
        if (all.All(s => s.Notes == all[0].Notes)) sitting.Notes = all[0].Notes;
        return sitting;
    }
}
