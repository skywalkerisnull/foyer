using Feeding.Data;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

/// <summary>
/// Grid view model combining a food item with its 7-day log window and stats.
/// </summary>
public class SolidFoodGridItem
{
    public SolidFood Food { get; set; } = null!;
    public DateOnly? IntroductionDate { get; set; }
    public DateOnly? LastLogDate { get; set; }
    public bool IsOverdue { get; set; }
    public int TotalLogCount { get; set; }
    /// <summary>Resolved frequency (food override → classification → null). Null = no check.</summary>
    public int? EffectiveFrequencyDays { get; set; }
    /// <summary>Keyed by LogDate — null if not logged on that date.</summary>
    public Dictionary<DateOnly, SolidFoodLog?> WeekLogs { get; set; } = new();
}

public class SolidsService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTimeService;
    private readonly ILogger<SolidsService> _logger;
    private readonly SubmissionDedupService? _dedup;

    public SolidsService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTimeService,
        ILogger<SolidsService> logger,
        SubmissionDedupService? dedup = null)
    {
        _contextFactory = contextFactory;
        _realTimeService = realTimeService;
        _logger = logger;
        _dedup = dedup;
    }

    private Task<T> WithNonceAsync<T>(string op, Guid? key, Func<Task<T>> create) where T : class =>
        _dedup is null ? create() : _dedup.RunIdempotentAsync(op, key, create);

    // ── Classifications ──────────────────────────────────────────────────────

    public async Task<List<FoodClassification>> GetClassificationsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FoodClassifications
            .OrderBy(c => c.Name)
            .ToListAsync();
    }

    public async Task<FoodClassification> AddClassificationAsync(string name, string? colour, int? frequencyDays = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var classification = new FoodClassification
        {
            Name = name.Trim(),
            Colour = colour,
            DefaultFrequencyDays = frequencyDays,
            CreatedAt = DateTime.UtcNow
        };
        context.FoodClassifications.Add(classification);
        await context.SaveChangesAsync();
        _logger.LogInformation("Added food classification {Name}", name);
        return classification;
    }

    public async Task UpdateClassificationAsync(int id, string name, string? colour, int? frequencyDays)
    {
        using var context = _contextFactory.CreateDbContext();
        var c = await context.FoodClassifications.FindAsync(id);
        if (c == null) return;
        c.Name = name.Trim();
        c.Colour = colour;
        c.DefaultFrequencyDays = frequencyDays;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task DeleteClassificationAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var c = await context.FoodClassifications.FindAsync(id);
        if (c == null) return;
        c.IsDeleted = true;
        c.DeletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
    }

    /// <summary>What a reaction on record, however old, may have been to, with everything <see cref="FoodRules.Reacted"/> adds. Deleted foods are in it.</summary>
    public async Task<ReactedFoods> GetReactedAsync()
    {
        var foods = await GetFoodsAsync(includeDeleted: true);
        using var context = _contextFactory.CreateDbContext();
        // From the reactions, and past the filter: a food deleted since is still what it was to.
        var suspected = await context.FoodReactions.IgnoreQueryFilters([FeedingContext.Deleted]).Where(r => !r.IsDeleted).SelectMany(r => r.SuspectedFoods.Select(f => f.Id)).Distinct().ToListAsync();
        var ids = FoodRules.Reacted(foods, suspected);
        return new(ids, [.. foods.Where(f => ids.Contains(f.Id))]);
    }

    // ── Foods ────────────────────────────────────────────────────────────────

    public async Task<List<SolidFood>> GetFoodsAsync(bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.SolidFoods.AsQueryable();

        return await query
            .AsNoTrackingWithIdentityResolution()
            .Include(f => f.Classifications)
            .Include(f => f.HierarchyAsChild)
            .Include(f => f.HierarchyAsParent)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();
    }

    public async Task<SolidFood> AddFoodAsync(string name, int? frequencyDays, List<int> classificationIds, FoodTier tier = FoodTier.Food)
    {
        using var context = _contextFactory.CreateDbContext();

        var maxSort = await context.SolidFoods.MaxAsync(f => (int?)f.SortOrder) ?? 0;
        var food = new SolidFood
        {
            Name = name.Trim(),
            DefaultFrequencyDays = frequencyDays,
            Tier = tier,
            SortOrder = maxSort + 10,
            CreatedAt = DateTime.UtcNow
        };

        if (classificationIds.Count > 0)
        {
            var classifications = await context.FoodClassifications
                .Where(c => classificationIds.Contains(c.Id))
                .ToListAsync();
            foreach (var c in classifications)
                food.Classifications.Add(c);
        }

        context.SolidFoods.Add(food);
        await context.SaveChangesAsync();
        _logger.LogInformation("Added solid food {Name}", name);
        await _realTimeService.NotifyDataChanged();
        return food;
    }

    public async Task UpdateFoodAsync(int id, string name, int? frequencyDays, List<int> classificationIds, FoodTier? tier = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var food = await context.SolidFoods
            .Include(f => f.Classifications)
            .FirstOrDefaultAsync(f => f.Id == id);
        if (food == null) return;

        food.Name = name.Trim();
        food.DefaultFrequencyDays = frequencyDays;
        if (tier.HasValue) food.Tier = tier.Value;
        food.UpdatedAt = DateTime.UtcNow;

        food.Classifications.Clear();
        if (classificationIds.Count > 0)
        {
            var classifications = await context.FoodClassifications
                .Where(c => classificationIds.Contains(c.Id))
                .ToListAsync();
            foreach (var c in classifications)
                food.Classifications.Add(c);
        }

        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task DeleteFoodAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var food = await context.SolidFoods.FindAsync(id);
        if (food == null) return;
        food.IsDeleted = true;
        food.DeletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task RestoreFoodAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var food = await context.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(f => f.Id == id);
        if (food == null) return;
        food.IsDeleted = false;
        food.DeletedAt = null;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task UpdateSortOrdersAsync(List<(int Id, int SortOrder)> updates)
    {
        using var context = _contextFactory.CreateDbContext();
        foreach (var (foodId, sortOrder) in updates)
        {
            var food = await context.SolidFoods.FindAsync(foodId);
            if (food != null)
            {
                food.SortOrder = sortOrder;
                food.UpdatedAt = DateTime.UtcNow;
            }
        }
        await context.SaveChangesAsync();
    }

    // ── Grid data ────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns grid items for the given 7-day window, sorted by SortOrder.
    /// Includes introduction date, last-log date, overdue flag, and per-day log state.
    /// </summary>
    /// <param name="localToday">User-local "today" (caller converts via
    /// ITimezoneSessionService) — drives the per-food due/overdue status. Passed
    /// in, not read from the server clock, so it matches the user-local LogDates.</param>
    public async Task<List<SolidFoodGridItem>> GetGridDataAsync(DateOnly[] dates, DateOnly localToday)
    {
        using var context = _contextFactory.CreateDbContext();

        var foods = await context.SolidFoods
            .AsNoTrackingWithIdentityResolution()
            .Include(f => f.Classifications)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();

        var startDate = dates.Min();
        var endDate = dates.Max();

        // Window logs (active only, for grid display)
        var windowLogs = await context.SolidFoodLogs
            .AsNoTracking()
            .Where(l => l.LogDate >= startDate && l.LogDate <= endDate)
            .ToListAsync();

        // Per-food stats across all time (use IgnoreQueryFilters so
        // soft-deleted logs still count toward intro date)
        var allLogs = await context.SolidFoodLogs
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .Where(l => !l.IsDeleted)
            .GroupBy(l => l.FoodId)
            .Select(g => new
            {
                FoodId = g.Key,
                IntroDate = g.Min(l => l.LogDate),
                LastDate = g.Max(l => l.LogDate),
                Count = g.Count()
            })
            .ToListAsync();

        var introMap = allLogs.ToDictionary(x => x.FoodId, x => (DateOnly?)x.IntroDate);
        var lastMap  = allLogs.ToDictionary(x => x.FoodId, x => (DateOnly?)x.LastDate);
        var countMap = allLogs.ToDictionary(x => x.FoodId, x => x.Count);

        var today = localToday;

        var items = new List<SolidFoodGridItem>();
        foreach (var food in foods)
        {
            introMap.TryGetValue(food.Id, out var introDate);
            lastMap.TryGetValue(food.Id, out var lastDate);
            countMap.TryGetValue(food.Id, out var logCount);

            var effectiveFrequency = GetEffectiveFrequencyDays(food);
            bool isOverdue = false;
            if (effectiveFrequency is > 0 && introDate.HasValue && lastDate.HasValue)
                isOverdue = today.DayNumber - lastDate.Value.DayNumber > effectiveFrequency.Value;

            var weekLogs = new Dictionary<DateOnly, SolidFoodLog?>();
            foreach (var date in dates)
            {
                var log = windowLogs.FirstOrDefault(l => l.FoodId == food.Id && l.LogDate == date);
                weekLogs[date] = log;
            }

            items.Add(new SolidFoodGridItem
            {
                Food                 = food,
                IntroductionDate     = introDate,
                LastLogDate          = lastDate,
                IsOverdue            = isOverdue,
                TotalLogCount        = logCount,
                EffectiveFrequencyDays = effectiveFrequency,
                WeekLogs             = weekLogs
            });
        }

        return items;
    }

    /// <summary>
    /// Resolves the effective frequency (in days) for a food.
    /// Priority: food's own override → most restrictive classification frequency → null (no check).
    /// </summary>
    public static int? GetEffectiveFrequencyDays(SolidFood food)
    {
        if (food.DefaultFrequencyDays.HasValue)
            return food.DefaultFrequencyDays.Value;

        // Use the most restrictive (smallest non-null, non-zero) classification frequency
        var classFreqs = food.Classifications
            .Select(c => c.DefaultFrequencyDays)
            .Where(f => f.HasValue && f.Value > 0)
            .Select(f => f!.Value)
            .ToList();

        if (classFreqs.Count > 0)
            return classFreqs.Min();

        // Check if any classification says "once only" (0)
        if (food.Classifications.Any(c => c.DefaultFrequencyDays == 0))
            return 0;

        return null; // no frequency requirement
    }

    // ── Logging ──────────────────────────────────────────────────────────────

    public Task<SolidFoodLog> LogFoodAsync(
        int foodId,
        DateOnly logDate,
        MealType? mealType,
        string? notes = null,
        DateTime? loggedAtUtc = null,
        Guid? submissionKey = null) =>
        WithNonceAsync("food-log", submissionKey, async () =>
        {
            using var context = _contextFactory.CreateDbContext();
            // loggedAtUtc carries the user-picked time-of-day from the WhenPicker.
            // The timeline sorts + displays by this column, so silently snapping
            // to DateTime.UtcNow makes back-dated entries show up at the wrong
            // hour (e.g. logging 16:30 lunch at 22:15 appeared at 22:15). Default
            // to "now" only when the caller doesn't provide a value.
            var when = loggedAtUtc ?? DateTime.UtcNow;
            var log = new SolidFoodLog
            {
                FoodId   = foodId,
                LogDate  = logDate,
                LoggedAt = when,
                MealType = mealType,
                Notes    = notes,
                CreatedAt = DateTime.UtcNow
            };
            context.SolidFoodLogs.Add(log);
            await context.SaveChangesAsync();
            _logger.LogInformation("Logged food {FoodId} on {Date} ({MealType})", foodId, logDate, mealType);
            await _realTimeService.NotifyDataChanged();
            return log;
        });

    public async Task UnlogFoodAsync(int logId)
    {
        using var context = _contextFactory.CreateDbContext();
        var log = await context.SolidFoodLogs.FindAsync(logId);
        if (log == null) return;
        log.IsDeleted  = true;
        log.DeletedAt  = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task UpdateLogMealTypeAsync(int logId, MealType mealType)
    {
        using var context = _contextFactory.CreateDbContext();
        var log = await context.SolidFoodLogs.FindAsync(logId);
        if (log == null) return;
        log.MealType = mealType;
        log.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task<List<SolidFoodLog>> GetLogHistoryAsync(int? foodId = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = context.SolidFoodLogs
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .Include(l => l.Food)
            .AsQueryable();

        if (foodId.HasValue)
            query = query.Where(l => l.FoodId == foodId.Value);

        return await query
            .OrderByDescending(l => l.LogDate)
            .ThenByDescending(l => l.LoggedAt)
            .ToListAsync();
    }

    /// <summary>Returns recently given foods (past N days, active logs only).
    /// <paramref name="localToday"/> is the user-local today (caller-supplied).</summary>
    public async Task<List<SolidFood>> GetRecentFoodsAsync(DateOnly localToday, int days = 14)
    {
        using var context = _contextFactory.CreateDbContext();
        var since = localToday.AddDays(-days);
        var foodIds = await context.SolidFoodLogs
            .Where(l => l.LogDate >= since)
            .Select(l => l.FoodId)
            .Distinct()
            .ToListAsync();

        return await context.SolidFoods
            .Include(f => f.Classifications)
            .Where(f => foodIds.Contains(f.Id))
            .OrderBy(f => f.Name)
            .ToListAsync();
    }

    public static MealType InferMealType(DateTime now)
    {
        return now.Hour switch
        {
            < 10 => MealType.Breakfast,
            < 14 => MealType.Lunch,
            < 17 => MealType.Snack,
            _    => MealType.Dinner
        };
    }

    /// <summary>
    /// Gets food logs within a date range. When <paramref name="excludeMealComponents"/>
    /// is true (default false), per-component logs created by a MealLog expansion
    /// are filtered out — useful for the timeline / recent activity views where
    /// the parent MealLog represents the whole meal and surfacing each component
    /// would create noise.
    /// </summary>
    public async Task<List<SolidFoodLog>> GetLogsInRangeAsync(
        DateOnly start,
        DateOnly end,
        bool includeDeleted = false,
        bool excludeMealComponents = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.SolidFoodLogs.AsQueryable();
        query = query.Where(l => l.LogDate >= start && l.LogDate <= end);
        if (excludeMealComponents)
        {
            query = query.Where(l => l.MealLogId == null);
        }
        return await query
            .Include(l => l.Food)
            .OrderByDescending(l => l.LogDate)
            .ThenByDescending(l => l.LoggedAt)
            .ToListAsync();
    }

    /// <summary>
    /// Restores a soft-deleted food log entry.
    /// </summary>
    public async Task RestoreLogAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var log = await context.SolidFoodLogs
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .FirstOrDefaultAsync(l => l.Id == id);
        if (log == null) return;
        log.IsDeleted = false;
        log.DeletedAt = null;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    /// <summary>
    /// Updates an existing food log entry's date, time-of-day, meal type, and
    /// notes. loggedAtUtc carries the user-picked instant from the DetailSheet
    /// time pills — when null, LoggedAt is left untouched (legacy callers that
    /// only edit meal-type/notes don't accidentally clobber the original time).
    /// </summary>
    public async Task UpdateLogAsync(int id, DateOnly logDate, MealType? mealType, string? notes, DateTime? loggedAtUtc = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var log = await context.SolidFoodLogs.FindAsync(id);
        if (log == null) return;
        log.LogDate  = logDate;
        log.MealType = mealType;
        log.Notes    = notes?.Trim();
        if (loggedAtUtc.HasValue) log.LoggedAt = loggedAtUtc.Value;
        log.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    // ── Hierarchy management ─────────────────────────────────────────────────

    /// <summary>
    /// Replaces all parent links for a food. Silently ignores self-links.
    /// </summary>
    public async Task SetFoodParentsAsync(int foodId, List<int> parentIds)
    {
        using var context = _contextFactory.CreateDbContext();

        // Remove existing parent links for this food
        var existing = await context.SolidFoodHierarchy
            .Where(h => h.ChildId == foodId)
            .ToListAsync();
        context.SolidFoodHierarchy.RemoveRange(existing);

        // Add new ones (skip self-link)
        foreach (var parentId in parentIds.Distinct().Where(p => p != foodId))
        {
            context.SolidFoodHierarchy.Add(new SolidFoodHierarchy
            {
                ParentId = parentId,
                ChildId = foodId
            });
        }

        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    // ── Allergen summary ─────────────────────────────────────────────────────

    /// <summary>
    /// Returns allergen groups for the dashboard card.
    /// Groups by top-level allergen node (Allergen-tagged, no allergen ancestor).
    /// Each group covers its entire descendant subtree so no food is listed twice.
    /// </summary>
    /// <param name="localToday">
    /// The user's local "today" (the caller converts via ITimezoneSessionService).
    /// Used for the 7-day count + due-by reckoning. Passed in rather than read
    /// from the server clock so the window matches the user-local LogDates —
    /// otherwise the count is off by one near the UTC/local day boundary.
    /// </param>
    public async Task<List<AllergenGroupSummary>> GetAllergenSummaryAsync(DateOnly localToday)
    {
        using var context = _contextFactory.CreateDbContext();

        var today = localToday;
        var sevenDaysAgo = today.AddDays(-6);

        // Load all non-deleted foods with classifications and hierarchy links
        var allFoods = await context.SolidFoods
            .AsNoTrackingWithIdentityResolution()
            .Include(f => f.Classifications)
            .Include(f => f.HierarchyAsParent)
            .Include(f => f.HierarchyAsChild)
            .ToListAsync();

        var foodById = allFoods.ToDictionary(f => f.Id);

        // Children map: parentId → list of child IDs (only for non-deleted foods)
        var childrenMap = allFoods.ToDictionary(
            f => f.Id,
            f => f.HierarchyAsParent.Select(l => l.ChildId).Where(foodById.ContainsKey).ToList());

        // All foods tagged Allergen
        var allergenFoodIds = allFoods
            .Where(f => f.Classifications.Any(c =>
                string.Equals(c.Name, "Allergen", StringComparison.OrdinalIgnoreCase)))
            .Select(f => f.Id)
            .ToHashSet();

        // Top-level allergens: Allergen-tagged with no parent that is also Allergen-tagged
        var topLevelAllergens = allFoods
            .Where(f => allergenFoodIds.Contains(f.Id) &&
                        !f.HierarchyAsChild.Any(l => allergenFoodIds.Contains(l.ParentId)))
            .OrderBy(f => f.Name)
            .ToList();

        // Logs in the past 7 days
        var recentLogs = await context.SolidFoodLogs
            .AsNoTracking()
            .Where(l => l.LogDate >= sevenDaysAgo && l.LogDate <= today)
            .ToListAsync();

        // All-time per-food intro/last/count so we can derive overdue+due-soon
        // without another round-trip. IsDeleted is filtered (soft-delete query
        // filter); reactivating a deleted log will re-include it.
        var allTime = await context.SolidFoodLogs
            .GroupBy(l => l.FoodId)
            .Select(g => new { FoodId = g.Key, LastDate = g.Max(l => l.LogDate) })
            .ToListAsync();
        var lastDateByFoodId = allTime.ToDictionary(x => x.FoodId, x => x.LastDate);
        var introducedFoodIds = allTime.Select(x => x.FoodId).ToHashSet();

        var result = new List<AllergenGroupSummary>();

        foreach (var root in topLevelAllergens)
        {
            var descendantIds = GetAllDescendantIds(root.Id, childrenMap);
            var groupIds = new HashSet<int>(descendantIds) { root.Id };

            var groupLogs = recentLogs.Where(l => groupIds.Contains(l.FoodId)).ToList();

            // Per-food log count this week
            var loggedItems = groupLogs
                .GroupBy(l => l.FoodId)
                .Where(g => foodById.ContainsKey(g.Key))
                .Select(g => new AllergenLogItem(foodById[g.Key], g.Count()))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Food.Name)
                .ToList();

            var loggedFoodIds = loggedItems.Select(x => x.Food.Id).ToHashSet();

            // Introduced but not given this week (within this group)
            var introNotGiven = groupIds
                .Where(id => foodById.ContainsKey(id) &&
                             introducedFoodIds.Contains(id) &&
                             !loggedFoodIds.Contains(id))
                .Select(id => foodById[id])
                .OrderBy(f => f.Name)
                .ToList();

            // All-time most recent log across the whole subtree, used to
            // compute DueDate alongside the root's effective frequency.
            DateOnly? lastGivenDate = null;
            foreach (var id in groupIds)
            {
                if (lastDateByFoodId.TryGetValue(id, out var d) &&
                    (lastGivenDate is null || d > lastGivenDate.Value))
                {
                    lastGivenDate = d;
                }
            }
            var rootFreq = GetEffectiveFrequencyDays(root);
            DateOnly? dueDate = (lastGivenDate.HasValue && rootFreq is > 0)
                ? lastGivenDate.Value.AddDays(rootFreq.Value)
                : null;

            result.Add(new AllergenGroupSummary
            {
                RootNode = root,
                TotalLogsLast7Days = groupLogs.Count,
                IsIntroduced = groupIds.Any(introducedFoodIds.Contains),
                LoggedItems = loggedItems,
                IntroducedNotGiven = introNotGiven,
                LastGivenDate = lastGivenDate,
                EffectiveFrequencyDays = rootFreq,
                DueDate = dueDate
            });
        }

        return result;
    }

    /// <summary>
    /// Returns all descendant IDs of a node (not including the node itself).
    /// Guards against cycles.
    /// </summary>
    private static HashSet<int> GetAllDescendantIds(int rootId, Dictionary<int, List<int>> childrenMap)
    {
        var visited = new HashSet<int>();
        var queue = new Queue<int>();

        if (childrenMap.TryGetValue(rootId, out var rootChildren))
            foreach (var c in rootChildren)
                queue.Enqueue(c);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current)) continue;

            if (childrenMap.TryGetValue(current, out var children))
                foreach (var child in children)
                    if (!visited.Contains(child))
                        queue.Enqueue(child);
        }

        return visited;
    }

    // ── Recent root introductions (dashboard) ───────────────────────────────

    /// <summary>
    /// Returns the most recent ROOT-food introductions. A "root" is a SolidFood
    /// with no parents in the hierarchy. A root is considered introduced the
    /// first time it OR any of its descendants is logged (so logging "Plain
    /// flour" surfaces "Wheat" as introduced; logging a meal that expands to
    /// component foods surfaces those components' roots).
    ///
    /// Per-row context attribution (via meal / via descendant food) makes it
    /// clear WHERE the introduction came from without listing every component.
    /// </summary>
    public async Task<List<RootIntroduction>> GetRecentRootIntroductionsAsync(int limit = 3)
    {
        using var context = _contextFactory.CreateDbContext();

        var foods = await context.SolidFoods
            .Include(f => f.HierarchyAsChild)
            .Include(f => f.HierarchyAsParent)
            .ToListAsync();
        var foodById = foods.ToDictionary(f => f.Id);

        // Pull ONLY the first log per FoodId. Done as two queries so the
        // shape translates on both PostgreSQL and the EF InMemory provider
        // used by tests (a single GroupBy → entity.Select fails to translate
        // on InMemory). Step 1 is a primitive-only GroupBy returning the
        // earliest log Id per food — small result set. Step 2 fetches just
        // those rows with the Meal nav for the via-meal attribution.
        var firstLogIds = await context.SolidFoodLogs
            .GroupBy(l => l.FoodId)
            .Select(g => g
                .OrderBy(l => l.LogDate)
                .ThenBy(l => l.LoggedAt)
                .Select(l => l.Id)
                .First())
            .ToListAsync();

        var firstLogRows = await context.SolidFoodLogs
            .Where(l => firstLogIds.Contains(l.Id))
            .Include(l => l.MealLog)
                .ThenInclude(m => m!.Meal)
            .ToListAsync();

        var firstLogByFoodId = firstLogRows.ToDictionary(
            l => l.FoodId,
            l => new FirstLogProjection(l.FoodId, l.LogDate, l.LoggedAt, l.MealLog?.Meal?.Name));

        // Roots = Ingredient-tier foods. These are the milestone units we want
        // to surface on the dashboard ("Wheat introduced", not "Plain flour").
        // Pre-tier installations backfilled roots-of-hierarchy to Ingredient,
        // so this matches historic behaviour while honouring user re-tagging.
        var roots = foods.Where(f => f.Tier == FoodTier.Ingredient).ToList();

        var results = new List<RootIntroduction>();
        foreach (var root in roots)
        {
            // Subtree = root + all descendants (handles multi-level chains).
            var descendantIds = GetAllDescendantIdsFromRoot(root.Id, foodById);
            var subtreeIds = new HashSet<int>(descendantIds) { root.Id };

            FirstLogProjection? earliest = null;
            foreach (var id in subtreeIds)
            {
                if (!firstLogByFoodId.TryGetValue(id, out var log)) continue;
                if (earliest is null
                    || log.LogDate < earliest.LogDate
                    || (log.LogDate == earliest.LogDate && log.LoggedAt < earliest.LoggedAt))
                {
                    earliest = log;
                }
            }
            if (earliest is null) continue;

            var viaFood = earliest.FoodId == root.Id
                ? null
                : foodById.TryGetValue(earliest.FoodId, out var f) ? f.Name : null;
            var viaMeal = earliest.MealName;

            results.Add(new RootIntroduction(root, earliest.LogDate, viaFood, viaMeal));
        }

        return results
            .OrderByDescending(r => r.Date)
            .Take(limit)
            .ToList();
    }

    private sealed record FirstLogProjection(int FoodId, DateOnly LogDate, DateTime LoggedAt, string? MealName);

    private static HashSet<int> GetAllDescendantIdsFromRoot(int rootId, Dictionary<int, SolidFood> foodById)
    {
        var visited = new HashSet<int>();
        var queue = new Queue<int>();
        if (foodById.TryGetValue(rootId, out var root))
            foreach (var link in root.HierarchyAsParent)
                queue.Enqueue(link.ChildId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current)) continue;
            if (!foodById.TryGetValue(current, out var cur)) continue;
            foreach (var link in cur.HierarchyAsParent)
                if (!visited.Contains(link.ChildId)) queue.Enqueue(link.ChildId);
        }
        return visited;
    }
}

/// <summary>
/// A root food's introduction event for the dashboard "Recent introduced" card.
/// ViaFood / ViaMeal hold the *source* of the introduction when it came from
/// a descendant food or a meal expansion respectively — both nullable for direct
/// root logs.
/// </summary>
public record RootIntroduction(SolidFood Root, DateOnly Date, string? ViaFood, string? ViaMeal);

public record AllergenLogItem(SolidFood Food, int Count);

public class AllergenGroupSummary
{
    /// <summary>Top-level allergen node (Allergen-tagged, no allergen ancestor).</summary>
    public SolidFood RootNode { get; set; } = null!;
    /// <summary>Total logs across the whole subtree in the past 7 days.</summary>
    public int TotalLogsLast7Days { get; set; }
    /// <summary>True if any node in the subtree has ever been logged.</summary>
    public bool IsIntroduced { get; set; }
    /// <summary>Specific foods logged this week with their counts.</summary>
    public List<AllergenLogItem> LoggedItems { get; set; } = new();
    /// <summary>Foods in the subtree that are introduced but not given this week.</summary>
    public List<SolidFood> IntroducedNotGiven { get; set; } = new();
    /// <summary>All-time most recent log date for any food in the subtree.</summary>
    public DateOnly? LastGivenDate { get; set; }
    /// <summary>Effective frequency (days) for the root allergen — used to derive DueDate.</summary>
    public int? EffectiveFrequencyDays { get; set; }
    /// <summary>LastGivenDate + EffectiveFrequencyDays. Null if either is missing.</summary>
    public DateOnly? DueDate { get; set; }
}
