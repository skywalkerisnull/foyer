using Feeding.Data;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

/// <summary>
/// CRUD + logging for Meals — named composites of foods (e.g. "Sandwich" =
/// Bread + Lettuce + Tomato + Butter). Logging a meal expands into one
/// SolidFoodLog per component so existing allergen/intake queries see every
/// constituent food without needing to know about meals.
/// </summary>
public class MealService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTimeService;
    private readonly ILogger<MealService> _logger;
    private readonly SubmissionDedupService? _dedup;

    public MealService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTimeService,
        ILogger<MealService> logger,
        SubmissionDedupService? dedup = null)
    {
        _contextFactory = contextFactory;
        _realTimeService = realTimeService;
        _logger = logger;
        _dedup = dedup;
    }

    private Task<T> WithNonceAsync<T>(string op, Guid? key, Func<Task<T>> create) where T : class =>
        _dedup is null ? create() : _dedup.RunIdempotentAsync(op, key, create);

    // ── CRUD ─────────────────────────────────────────────────────────────────

    public async Task<List<Meal>> GetMealsAsync(bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.Meals.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.Meals.AsQueryable();

        return await query
            .Include(m => m.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id))
                .ThenInclude(c => c.Food)
                    .ThenInclude(f => f.Classifications)
            .OrderBy(m => m.SortOrder)
            .ThenBy(m => m.Name)
            .ToListAsync();
    }

    public async Task<Meal?> GetMealAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Meals
            .Include(m => m.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id))
                .ThenInclude(c => c.Food)
                    .ThenInclude(f => f.Classifications)
            .FirstOrDefaultAsync(m => m.Id == id);
    }

    public async Task<Meal> CreateMealAsync(string name, string? notes, List<(int FoodId, string? Notes)> components)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Meal name is required.", nameof(name));
        if (components.Count == 0)
            throw new ArgumentException("Meal must have at least one component.", nameof(components));

        using var context = _contextFactory.CreateDbContext();

        // Reject component IDs that don't exist or are soft-deleted — meals must
        // reference live foods so allergen rollups stay accurate.
        var foodIds = components.Select(c => c.FoodId).Distinct().ToList();
        var validIds = await context.SolidFoods
            .Where(f => foodIds.Contains(f.Id))
            .Select(f => f.Id)
            .ToListAsync();
        var missing = foodIds.Except(validIds).ToList();
        if (missing.Count > 0)
            throw new ArgumentException($"Unknown or deleted food ids: {string.Join(", ", missing)}", nameof(components));

        var maxSort = await context.Meals.IgnoreQueryFilters([FeedingContext.Deleted]).MaxAsync(m => (int?)m.SortOrder) ?? 0;
        var meal = new Meal
        {
            Name = name.Trim(),
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            SortOrder = maxSort + 10,
            CreatedAt = DateTime.UtcNow,
        };

        var order = 0;
        foreach (var (foodId, componentNotes) in components)
        {
            meal.Components.Add(new MealComponent
            {
                FoodId = foodId,
                Notes = string.IsNullOrWhiteSpace(componentNotes) ? null : componentNotes.Trim(),
                SortOrder = order++,
            });
        }

        context.Meals.Add(meal);
        await context.SaveChangesAsync();
        _logger.LogInformation("Created meal {Name} with {Count} components", name, components.Count);
        await _realTimeService.NotifyDataChanged();
        return meal;
    }

    public async Task UpdateMealAsync(int id, string name, string? notes, List<(int FoodId, string? Notes)> components)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Meal name is required.", nameof(name));
        if (components.Count == 0)
            throw new ArgumentException("Meal must have at least one component.", nameof(components));

        using var context = _contextFactory.CreateDbContext();
        var meal = await context.Meals
            .Include(m => m.Components)
            .FirstOrDefaultAsync(m => m.Id == id);
        if (meal == null) return;

        var foodIds = components.Select(c => c.FoodId).Distinct().ToList();
        var validIds = await context.SolidFoods
            .Where(f => foodIds.Contains(f.Id))
            .Select(f => f.Id)
            .ToListAsync();
        var missing = foodIds.Except(validIds).ToList();
        if (missing.Count > 0)
            throw new ArgumentException($"Unknown or deleted food ids: {string.Join(", ", missing)}", nameof(components));

        meal.Name = name.Trim();
        meal.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        meal.UpdatedAt = DateTime.UtcNow;

        // Replace components wholesale — order matters, partial updates would
        // require a stable id from callers that we don't surface yet.
        context.MealComponents.RemoveRange(meal.Components);
        meal.Components.Clear();

        var order = 0;
        foreach (var (foodId, componentNotes) in components)
        {
            meal.Components.Add(new MealComponent
            {
                MealId = meal.Id,
                FoodId = foodId,
                Notes = string.IsNullOrWhiteSpace(componentNotes) ? null : componentNotes.Trim(),
                SortOrder = order++,
            });
        }

        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task DeleteMealAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var meal = await context.Meals.FindAsync(id);
        if (meal == null) return;
        meal.IsDeleted = true;
        meal.DeletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task RestoreMealAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var meal = await context.Meals.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(m => m.Id == id);
        if (meal == null) return;
        meal.IsDeleted = false;
        meal.DeletedAt = null;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    // ── Logging ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Logs the meal as a single MealLog and expands it into per-component
    /// SolidFoodLog rows so allergen / intake queries pick up every food.
    /// Returns the created MealLog with its ComponentLogs collection populated.
    /// </summary>
    public Task<MealLog> LogMealAsync(
        int mealId,
        DateOnly logDate,
        MealType? mealType,
        string? notes = null,
        DateTime? loggedAtUtc = null,
        Guid? submissionKey = null) =>
        WithNonceAsync("meal-log", submissionKey, () => LogMealCoreAsync(mealId, logDate, mealType, notes, loggedAtUtc));

    private async Task<MealLog> LogMealCoreAsync(
        int mealId,
        DateOnly logDate,
        MealType? mealType,
        string? notes,
        DateTime? loggedAtUtc)
    {
        using var context = _contextFactory.CreateDbContext();
        var meal = await context.Meals
            .Include(m => m.Components)
            .FirstOrDefaultAsync(m => m.Id == mealId)
            ?? throw new InvalidOperationException($"Meal {mealId} not found or deleted.");

        if (meal.Components.Count == 0)
            throw new InvalidOperationException($"Meal {mealId} has no components and cannot be logged.");

        // loggedAtUtc carries the user-picked time-of-day from the WhenPicker so
        // back-dated meals show up at the right hour on the timeline. Default
        // to "now" only when the caller doesn't supply a value. The component
        // SolidFoodLog rows share the same LoggedAt so they sort together with
        // their parent meal.
        var when = loggedAtUtc ?? DateTime.UtcNow;
        var createdAt = DateTime.UtcNow;
        var mealLog = new MealLog
        {
            MealId = mealId,
            LogDate = logDate,
            LoggedAt = when,
            MealType = mealType,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            CreatedAt = createdAt,
        };
        context.MealLogs.Add(mealLog);
        // SaveChanges once to materialise mealLog.Id, then attach the per-component
        // logs in a second save so the FK back-reference is correct.
        await context.SaveChangesAsync();

        foreach (var component in meal.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id))
        {
            context.SolidFoodLogs.Add(new SolidFoodLog
            {
                FoodId = component.FoodId,
                LogDate = logDate,
                LoggedAt = when,
                MealType = mealType,
                Notes = component.Notes,
                MealLogId = mealLog.Id,
                CreatedAt = createdAt,
            });
        }
        await context.SaveChangesAsync();

        _logger.LogInformation(
            "Logged meal {MealId} on {Date} as {ComponentCount} component food logs",
            mealId, logDate, meal.Components.Count);
        await _realTimeService.NotifyDataChanged();

        // Re-read so the returned MealLog has ComponentLogs populated for callers.
        return await context.MealLogs
            .Include(m => m.ComponentLogs)
            .FirstAsync(m => m.Id == mealLog.Id);
    }

    /// <summary>
    /// Soft-deletes a MealLog and all of its component SolidFoodLog rows so the
    /// meal vanishes atomically from history.
    /// </summary>
    public async Task UnlogMealAsync(int mealLogId)
    {
        using var context = _contextFactory.CreateDbContext();
        var mealLog = await context.MealLogs
            .Include(m => m.ComponentLogs)
            .FirstOrDefaultAsync(m => m.Id == mealLogId);
        if (mealLog == null) return;

        var now = DateTime.UtcNow;
        mealLog.IsDeleted = true;
        mealLog.DeletedAt = now;
        foreach (var component in mealLog.ComponentLogs)
        {
            component.IsDeleted = true;
            component.DeletedAt = now;
        }
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    /// <summary>
    /// Updates editable fields on a MealLog (date, time-of-day, meal slot,
    /// notes). Component composition is NOT editable here — that lives on the
    /// Meal definition in Manage Foods. The new LogDate, MealType, and
    /// LoggedAt cascade to the per-component SolidFoodLog rows so the
    /// timeline + intake queries stay in sync. loggedAtUtc null = leave the
    /// time unchanged (legacy callers that don't care about hour-of-day).
    /// </summary>
    public async Task UpdateMealLogAsync(
        int mealLogId,
        DateOnly logDate,
        MealType? mealType,
        string? notes,
        DateTime? loggedAtUtc = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var ml = await context.MealLogs
            .Include(m => m.ComponentLogs)
            .FirstOrDefaultAsync(m => m.Id == mealLogId);
        if (ml == null) return;

        ml.LogDate = logDate;
        ml.MealType = mealType;
        ml.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (loggedAtUtc.HasValue) ml.LoggedAt = loggedAtUtc.Value;
        ml.UpdatedAt = DateTime.UtcNow;

        foreach (var c in ml.ComponentLogs)
        {
            c.LogDate = logDate;
            c.MealType = mealType;
            if (loggedAtUtc.HasValue) c.LoggedAt = loggedAtUtc.Value;
        }
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    /// <summary>
    /// Restores a previously-unlogged MealLog: clears IsDeleted on the meal
    /// row AND every linked component SolidFoodLog so the past timeline +
    /// allergen queries pick the meal back up as one atomic action.
    /// </summary>
    public async Task RestoreMealLogAsync(int mealLogId)
    {
        using var context = _contextFactory.CreateDbContext();
        var mealLog = await context.MealLogs
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .Include(m => m.ComponentLogs)
            .FirstOrDefaultAsync(m => m.Id == mealLogId);
        if (mealLog == null) return;

        mealLog.IsDeleted = false;
        mealLog.DeletedAt = null;
        foreach (var component in mealLog.ComponentLogs)
        {
            component.IsDeleted = false;
            component.DeletedAt = null;
        }
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task<List<MealLog>> GetMealLogsInRangeAsync(DateOnly start, DateOnly end, bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.MealLogs.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.MealLogs.AsQueryable();

        return await query
            .Include(m => m.Meal)
            .Include(m => m.ComponentLogs)
                .ThenInclude(l => l.Food)
            .Where(m => m.LogDate >= start && m.LogDate <= end)
            .OrderByDescending(m => m.LogDate)
            .ThenByDescending(m => m.LoggedAt)
            .ToListAsync();
    }
}
