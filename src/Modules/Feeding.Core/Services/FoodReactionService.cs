using Feeding.Data;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public class FoodReactionService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<FoodReactionService> _logger;
    private readonly IRealTimeService? _realTime;

    public FoodReactionService(
        IDbContextFactory<FeedingContext> contextFactory,
        ILogger<FoodReactionService> logger,
        IRealTimeService? realTime = null)
    {
        _contextFactory = contextFactory;
        _logger = logger;
        _realTime = realTime;
    }

    private Task NotifyAsync() => _realTime?.NotifyDataChanged() ?? Task.CompletedTask;

    /// <summary>
    /// The foods a reaction on record, however old, may have been to: the one place that's read, for the pages, the API and Lumen alike. <paramref name="foods"/> is every food, deleted ones too,
    /// as one deleted since is still what it was to.
    /// </summary>
    public static async Task<IReadOnlySet<int>> SuspectedAsync(FeedingContext context, IReadOnlyCollection<SolidFood> foods, CancellationToken ct = default)
    {
        // From the reactions, and past the filter that hides deleted foods.
        var suspected = (await context.FoodReactions.IgnoreQueryFilters([FeedingContext.Deleted]).Where(r => !r.IsDeleted).SelectMany(r => r.SuspectedFoods.Select(f => f.Id)).Distinct().ToListAsync(ct)).ToHashSet();
        // One deleted and added again, or down twice, is the same food to a baby.
        var names = foods.Where(f => suspected.Contains(f.Id)).Select(f => f.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        suspected.UnionWith(foods.Where(f => names.Contains(f.Name.Trim())).Select(f => f.Id));
        return suspected;
    }

    public async Task<List<FoodReaction>> GetReactionsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FoodReactions
            .Include(r => r.SuspectedFoods)
            .OrderByDescending(r => r.ReactionDate)
            .ThenByDescending(r => r.ObservedAt)
            .ToListAsync();
    }

    public async Task<FoodReaction> AddReactionAsync(
        DateOnly reactionDate,
        string description,
        string? suspectedCause,
        List<int> suspectedFoodIds,
        string? notes = null,
        ReactionSeverity severity = ReactionSeverity.Mild,
        DateTime? observedAtUtc = null)
    {
        using var context = _contextFactory.CreateDbContext();

        var reaction = new FoodReaction
        {
            ReactionDate   = reactionDate,
            Description    = description.Trim(),
            SuspectedCause = suspectedCause?.Trim(),
            Notes          = notes?.Trim(),
            Severity       = severity,
            ObservedAt     = observedAtUtc.HasValue
                ? DateTime.SpecifyKind(observedAtUtc.Value, DateTimeKind.Utc)
                : DateTime.UtcNow,
            CreatedAt      = DateTime.UtcNow
        };

        if (suspectedFoodIds.Count > 0)
        {
            var foods = await context.SolidFoods
                .Where(f => suspectedFoodIds.Contains(f.Id))
                .ToListAsync();
            foreach (var food in foods)
                reaction.SuspectedFoods.Add(food);
        }

        context.FoodReactions.Add(reaction);
        await context.SaveChangesAsync();
        await NotifyAsync();
        _logger.LogInformation("Recorded food reaction on {Date}", reactionDate);
        return reaction;
    }

    public async Task UpdateReactionAsync(
        int id,
        DateOnly reactionDate,
        string description,
        string? suspectedCause,
        List<int> suspectedFoodIds,
        string? notes = null,
        ReactionSeverity? severity = null,
        DateTime? observedAtUtc = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var reaction = await context.FoodReactions
            .Include(r => r.SuspectedFoods)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (reaction == null) return;

        reaction.ReactionDate   = reactionDate;
        reaction.Description    = description.Trim();
        reaction.SuspectedCause = suspectedCause?.Trim();
        reaction.Notes          = notes?.Trim();
        reaction.UpdatedAt      = DateTime.UtcNow;
        if (severity.HasValue) reaction.Severity = severity.Value;
        if (observedAtUtc.HasValue)
            reaction.ObservedAt = DateTime.SpecifyKind(observedAtUtc.Value, DateTimeKind.Utc);

        reaction.SuspectedFoods.Clear();
        if (suspectedFoodIds.Count > 0)
        {
            var foods = await context.SolidFoods
                .Where(f => suspectedFoodIds.Contains(f.Id))
                .ToListAsync();
            foreach (var food in foods)
                reaction.SuspectedFoods.Add(food);
        }

        await context.SaveChangesAsync();
        await NotifyAsync();
    }

    public async Task DeleteReactionAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var reaction = await context.FoodReactions.FindAsync(id);
        if (reaction == null) return;
        reaction.IsDeleted  = true;
        reaction.DeletedAt  = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await NotifyAsync();
    }

    /// <summary>
    /// Gets reactions within a date range, optionally including soft-deleted records.
    /// </summary>
    public async Task<List<FoodReaction>> GetReactionsInRangeAsync(DateOnly start, DateOnly end, bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.FoodReactions.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.FoodReactions.AsQueryable();
        return await query
            .Include(r => r.SuspectedFoods)
            .Where(r => r.ReactionDate >= start && r.ReactionDate <= end)
            .OrderByDescending(r => r.ReactionDate)
            .ThenByDescending(r => r.ObservedAt)
            .ToListAsync();
    }

    /// <summary>
    /// Restores a soft-deleted reaction.
    /// </summary>
    public async Task RestoreReactionAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var reaction = await context.FoodReactions
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .FirstOrDefaultAsync(r => r.Id == id);
        if (reaction == null) return;
        reaction.IsDeleted = false;
        reaction.DeletedAt = null;
        reaction.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await NotifyAsync();
        _logger.LogInformation("Restored food reaction {Id}", id);
    }
}
