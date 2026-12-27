using Feeding.Data;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public class FoodPlanService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<FoodPlanService> _logger;
    private readonly IRealTimeService? _realTime;

    public FoodPlanService(
        IDbContextFactory<FeedingContext> contextFactory,
        ILogger<FoodPlanService> logger,
        IRealTimeService? realTime = null)
    {
        _contextFactory = contextFactory;
        _logger = logger;
        _realTime = realTime;
    }

    private Task NotifyAsync() => _realTime?.NotifyDataChanged() ?? Task.CompletedTask;

    public async Task<List<FoodPlan>> GetPlanAsync(DateOnly startDate, int days = 14)
    {
        using var context = _contextFactory.CreateDbContext();
        var endDate = startDate.AddDays(days - 1);
        return await context.FoodPlans
            .Include(p => p.Food)
                .ThenInclude(f => f!.Classifications)
            .Include(p => p.Meal)
            .Where(p => p.PlanDate >= startDate && p.PlanDate <= endDate)
            .OrderBy(p => p.PlanDate)
            .ThenBy(p => p.MealType)
            .ToListAsync();
    }

    public async Task<FoodPlan> AddPlanEntryAsync(int foodId, DateOnly planDate, MealType mealType, string? notes = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var plan = new FoodPlan
        {
            FoodId    = foodId,
            PlanDate  = planDate,
            MealType  = mealType,
            Notes     = notes,
            CreatedAt = DateTime.UtcNow
        };
        context.FoodPlans.Add(plan);
        await context.SaveChangesAsync();
        await NotifyAsync();
        _logger.LogInformation("Added food plan entry: {FoodId} on {Date} ({MealType})", foodId, planDate, mealType);
        return plan;
    }

    /// <summary>Plan a whole meal (a named set of foods) into a slot. Mutually exclusive with a food entry.</summary>
    public async Task<FoodPlan> AddMealPlanEntryAsync(int mealId, DateOnly planDate, MealType mealType, string? notes = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var plan = new FoodPlan
        {
            MealId    = mealId,
            PlanDate  = planDate,
            MealType  = mealType,
            Notes     = notes,
            CreatedAt = DateTime.UtcNow
        };
        context.FoodPlans.Add(plan);
        await context.SaveChangesAsync();
        await NotifyAsync();
        _logger.LogInformation("Added meal plan entry: meal {MealId} on {Date} ({MealType})", mealId, planDate, mealType);
        return plan;
    }

    public async Task DeletePlanEntryAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var plan = await context.FoodPlans.FindAsync(id);
        if (plan == null) return;
        plan.IsDeleted  = true;
        plan.DeletedAt  = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await NotifyAsync();
    }

    /// <summary>
    /// Returns the next <paramref name="count"/> distinct meal slots (date + meal type)
    /// on or after today, each with all their planned food items.
    /// Used by the dashboard widget.
    /// </summary>
    public async Task<List<(DateOnly Date, MealType Meal, List<FoodPlan> Items)>> GetNextMealsAsync(DateOnly localToday, int count = 2)
    {
        using var context = _contextFactory.CreateDbContext();
        var today = localToday;
        var plans = await context.FoodPlans
            .Include(p => p.Food)
                .ThenInclude(f => f!.Classifications)
            .Include(p => p.Meal)
            .Where(p => p.PlanDate >= today)
            .OrderBy(p => p.PlanDate)
            .ThenBy(p => p.MealType)
            .ToListAsync();

        return plans
            .GroupBy(p => (p.PlanDate, p.MealType))
            .OrderBy(g => g.Key.PlanDate)
            .ThenBy(g => (int)g.Key.MealType)
            .Take(count)
            .Select(g => (g.Key.PlanDate, g.Key.MealType, g.ToList()))
            .ToList();
    }

    /// <summary>
    /// For a given window, returns plan entries alongside whether a matching
    /// actual log entry exists (plan adherence view).
    /// </summary>
    public async Task<List<(FoodPlan Plan, bool IsCompleted)>> GetAdherenceAsync(DateOnly start, DateOnly end)
    {
        using var context = _contextFactory.CreateDbContext();
        var plans = await context.FoodPlans
            .Include(p => p.Food)
            .Include(p => p.Meal)
            .Where(p => p.PlanDate >= start && p.PlanDate <= end)
            .OrderBy(p => p.PlanDate)
            .ThenBy(p => p.MealType)
            .ToListAsync();

        var logs = await context.SolidFoodLogs
            .Where(l => l.LogDate >= start && l.LogDate <= end)
            .ToListAsync();
        var mealLogs = await context.MealLogs
            .Where(l => l.LogDate >= start && l.LogDate <= end)
            .ToListAsync();

        return plans.Select(p =>
        {
            // A meal slot is met by a matching MealLog that day; a food slot by a
            // matching SolidFoodLog.
            var completed = p.MealId is { } mid
                ? mealLogs.Any(l => l.MealId == mid && l.LogDate == p.PlanDate)
                : logs.Any(l => l.FoodId == p.FoodId && l.LogDate == p.PlanDate);
            return (p, completed);
        }).ToList();
    }
}
