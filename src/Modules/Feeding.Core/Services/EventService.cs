using Feeding.Data;
using Feeding.Models.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

/// <summary>
/// CRUD for generic <see cref="BabyEvent"/> records (firsts, injuries, medical
/// events, notes). Follows the shared service pattern: short-lived contexts via
/// <see cref="IDbContextFactory{T}"/>, soft-delete, and a realtime nudge after
/// every mutation so connected clients refresh.
/// </summary>
public sealed class EventService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTime;
    private readonly ILogger<EventService> _logger;

    public EventService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTime,
        ILogger<EventService> logger)
    {
        _contextFactory = contextFactory;
        _realTime = realTime;
        _logger = logger;
    }

    public async Task<List<BabyEvent>> GetEventsInRangeAsync(DateTime fromUtc, DateTime toUtc, bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted ? context.Events.IgnoreQueryFilters([FeedingContext.Deleted]) : context.Events.AsQueryable();
        return await query
            .Where(e => e.OccurredAt >= fromUtc && e.OccurredAt <= toUtc)
            .OrderByDescending(e => e.OccurredAt)
            .ToListAsync();
    }

    public async Task<List<BabyEvent>> GetAllEventsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Events.OrderByDescending(e => e.OccurredAt).ToListAsync();
    }

    public async Task<BabyEvent?> GetEventAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Events.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(e => e.Id == id);
    }

    public async Task<BabyEvent> CreateEventAsync(BabyEvent ev)
    {
        using var context = _contextFactory.CreateDbContext();
        ev.OccurredAt = DateTime.SpecifyKind(ev.OccurredAt, DateTimeKind.Utc);
        ev.CreatedAt = DateTime.UtcNow;
        context.Events.Add(ev);
        await context.SaveChangesAsync();
        await _realTime.NotifyDataChanged();
        return ev;
    }

    /// <summary>Bulk-create events in a single transaction (used by Lumen's
    /// bulk-add confirm). Returns the number inserted.</summary>
    public async Task<int> CreateEventsAsync(IReadOnlyList<BabyEvent> events)
    {
        if (events.Count == 0) return 0;
        using var context = _contextFactory.CreateDbContext();
        var nowUtc = DateTime.UtcNow;
        foreach (var ev in events)
        {
            ev.OccurredAt = DateTime.SpecifyKind(ev.OccurredAt, DateTimeKind.Utc);
            ev.CreatedAt = nowUtc;
        }
        context.Events.AddRange(events);
        await context.SaveChangesAsync();
        await _realTime.NotifyDataChanged();
        return events.Count;
    }

    public async Task UpdateEventAsync(int id, DateTime occurredAtUtc, EventCategory category, string title, string? notes)
    {
        using var context = _contextFactory.CreateDbContext();
        var ev = await context.Events.FirstOrDefaultAsync(e => e.Id == id);
        if (ev is null) return;
        ev.OccurredAt = DateTime.SpecifyKind(occurredAtUtc, DateTimeKind.Utc);
        ev.Category = category;
        ev.Title = title;
        ev.Notes = notes;
        ev.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTime.NotifyDataChanged();
    }

    public async Task SoftDeleteEventAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var ev = await context.Events.FirstOrDefaultAsync(e => e.Id == id);
        if (ev is null) return;
        ev.IsDeleted = true;
        ev.DeletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await _realTime.NotifyDataChanged();
    }

    public async Task RestoreEventAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var ev = await context.Events.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(e => e.Id == id);
        if (ev is null) return;
        ev.IsDeleted = false;
        ev.DeletedAt = null;
        await context.SaveChangesAsync();
        await _realTime.NotifyDataChanged();
    }
}
