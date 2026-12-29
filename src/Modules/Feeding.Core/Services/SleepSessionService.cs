using Feeding.Data;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public class SleepSessionService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTimeService;
    private readonly ILogger<SleepSessionService> _logger;
    private readonly SleepStateSingleton _sleepState;

    public SleepSessionService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTimeService,
        ILogger<SleepSessionService> logger,
        SleepStateSingleton sleepState)
    {
        _contextFactory = contextFactory;
        _realTimeService = realTimeService;
        _logger = logger;
        _sleepState = sleepState;
    }

    /// <summary>
    /// Starts a new sleep session.
    /// </summary>
    /// <param name="startTimeUtc">
    /// Optional back-timed start instant in UTC. When null, defaults to
    /// <c>DateTime.UtcNow</c>. Values in the future are clamped to now;
    /// values more than six hours in the past are clamped to six hours ago.
    /// </param>
    /// <param name="saidAtUtc">When that was said, if it only arrived now. The six hours are from then.</param>
    public async Task<SleepSession> StartSleepSessionAsync(DateTime? startTimeUtc = null, Guid? clientId = null, DateTime? saidAtUtc = null)
    {
        var nowUtc = DateTime.UtcNow;
        var start = startTimeUtc ?? nowUtc;

        // Coerce to UTC kind for consistent persistence.
        if (start.Kind != DateTimeKind.Utc)
        {
            start = start.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(start, DateTimeKind.Utc)
                : start.ToUniversalTime();
        }

        // Clamp: not in the future, not more than 6 hours in the past.
        if (start > nowUtc) start = nowUtc;
        var earliest = (saidAtUtc ?? nowUtc).AddHours(-6);
        if (start < earliest) start = earliest;

        using var context = _contextFactory.CreateDbContext();

        // Duplicate-tap guard: if a fresh active session already exists,
        // return it instead of inserting a second one. Stops double-taps
        // and stale-UI scenarios from creating orphan twins (the root cause
        // of the Feb-Apr orphan pile-up that corrupted the dashboard
        // awake-counter). Freshness window mirrors EndCurrent's threshold.
        var freshnessThreshold = nowUtc.AddHours(-24);
        var existing = await context.SleepSessions
            .Where(s => s.EndTime == null && s.StartTime >= freshnessThreshold)
            .OrderByDescending(s => s.StartTime)
            .FirstOrDefaultAsync();
        if (existing is not null)
        {
            _logger.LogInformation(
                "SleepSessionService: start request collapsed onto existing active session {SessionId} (start={Start:o})",
                existing.Id, existing.StartTime);
            _sleepState.SetSleeping(existing.StartTime);
            return existing;
        }

        var session = new SleepSession
        {
            ClientId = clientId,
            StartTime = start,
            EndTime = null,
            DurationMinutes = null,
            CreatedAt = DateTime.UtcNow
        };

        context.SleepSessions.Add(session);
        await context.SaveChangesAsync();

        _logger.LogInformation("SleepSessionService started new sleep session {SessionId} (start={Start:o})",
            session.Id, session.StartTime);
        _sleepState.SetSleeping(session.StartTime);
        await _realTimeService.NotifyDataChanged();
        await _realTimeService.NotifySleepSessionChangedAsync(session.Id, "SleepStarted");

        return session;
    }

    /// <summary>
    /// Ends the most recent ongoing sleep session.
    /// </summary>
    /// <returns>True if a session was found and ended, false otherwise.</returns>
    /// <param name="at">When they woke, if that was before now. A sleep begun since goes on.</param>
    /// <param name="had">When the late one that woke them was had. A sleep begun then or after isn't one it ended.</param>
    public async Task<bool> EndCurrentSleepSessionAsync(DateTime? at = null, DateTime? had = null)
    {
        using var context = _contextFactory.CreateDbContext();

        // Find the most recent live sleep session — soft-delete filter applied
        // by the global query filter, so this won't match orphans. The 24h
        // freshness window is critical: without it, an ancient never-ended
        // orphan (e.g. a session from months ago whose EndTime was never set)
        // gets picked up as "current" by every feed/nappy auto-end call, and
        // its EndTime gets stamped with the event time. That breaks the
        // dashboard awake counter (it reads the latest EndTime in the table
        // and reports time-since-event, not time-since-real-sleep).
        // It's counted back from when they woke, which for one a phone kept may be long before it arrives.
        var endTime = at ?? DateTime.UtcNow;
        var freshnessThreshold = endTime.AddHours(-24);
        var currentSession = await context.SleepSessions
            .Where(s => s.EndTime == null && s.StartTime >= freshnessThreshold)
            .OrderByDescending(s => s.StartTime)
            .FirstOrDefaultAsync();

        if (currentSession is not null && (currentSession.StartTime >= endTime || currentSession.StartTime >= had)) return false;

        if (currentSession == null)
        {
            _logger.LogInformation("SleepSessionService: No active sleep session to end");
            // Defensive sync — keep the singleton honest even when no row to
            // end. Previously there was a "self-heal" fallback here that
            // restored deleted-but-not-ended orphans; removed because the
            // bug it guarded against (Delete-on-active leaving an orphan) is
            // fixed in DeleteSleepSessionAsync, and the fallback was instead
            // resurrecting genuinely-deleted ancient sessions on every feed
            // log, corrupting the dashboard's "awake since" calculation.
            _sleepState.SetAwake();
            return false;
        }

        currentSession.EndTime = endTime;
        currentSession.DurationMinutes = (int)(endTime - currentSession.StartTime).TotalMinutes;
        currentSession.UpdatedAt = DateTime.UtcNow;

        await context.SaveChangesAsync();

        _logger.LogInformation("SleepSessionService ended sleep session {SessionId} with duration {Minutes} minutes",
            currentSession.Id, currentSession.DurationMinutes);
        _sleepState.SetAwake();
        await _realTimeService.NotifyDataChanged();
        await _realTimeService.NotifySleepSessionChangedAsync(currentSession.Id, "SleepEnded");

        return true;
    }

    /// <summary>
    /// Checks if the baby is currently sleeping (has an active sleep session).
    /// </summary>
    public async Task<bool> GetCurrentSleepStateAsync() => await GetCurrentSessionAsync() is not null;

    /// <summary>
    /// Returns the currently-active sleep session (one row) or null if baby is awake.
    /// Use this when you only need the live session rather than scanning
    /// the full table — on a populated DB an unbounded scan stalls the UI.
    /// </summary>
    public async Task<SleepSession?> GetCurrentSessionAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        // One never ended isn't under way for ever: the same day's limit as starting and ending have.
        var freshnessThreshold = DateTime.UtcNow.AddHours(-24);
        return await context.SleepSessions
            .Where(s => s.EndTime == null && s.StartTime >= freshnessThreshold)
            .OrderByDescending(s => s.StartTime)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Gets all sleep sessions within a date range.
    /// </summary>
    public async Task<List<SleepSession>> GetSleepSessionsAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();
        
        // Ensure dates are in UTC
        var utcStart = startDate.Kind == DateTimeKind.Local 
            ? startDate.ToUniversalTime() 
            : startDate;
        var utcEnd = endDate.Kind == DateTimeKind.Local 
            ? endDate.ToUniversalTime() 
            : endDate;

        return await context.SleepSessions
            .Where(s => s.StartTime >= utcStart && s.StartTime <= utcEnd)
            .OrderByDescending(s => s.StartTime)
            .ToListAsync();
    }

    /// <summary>
    /// Adds a historical sleep session.
    /// </summary>
    public async Task<SleepSession> AddHistoricalSessionAsync(DateTime startTime, DateTime? endTime, Guid? clientId = null)
    {
        // Normalize times to UTC
        var utcStartTime = startTime.Kind == DateTimeKind.Local 
            ? startTime.ToUniversalTime() 
            : startTime;
        var utcEndTime = endTime?.Kind == DateTimeKind.Local 
            ? endTime.Value.ToUniversalTime() 
            : endTime;

        var session = new SleepSession
        {
            ClientId = clientId,
            StartTime = utcStartTime,
            EndTime = utcEndTime,
            CreatedAt = DateTime.UtcNow
        };

        // Calculate duration if end time is provided
        if (utcEndTime.HasValue)
        {
            session.DurationMinutes = (int)(utcEndTime.Value - utcStartTime).TotalMinutes;
        }

        using var context = _contextFactory.CreateDbContext();
        context.SleepSessions.Add(session);
        await context.SaveChangesAsync();

        _logger.LogInformation("SleepSessionService added historical session {SessionId} from {Start} to {End}",
            session.Id, session.StartTime, session.EndTime ?? utcStartTime);
        await _realTimeService.NotifySleepSessionChangedAsync(session.Id, "SleepAdded");

        return session;
    }

    /// <summary>
    /// Updates an existing sleep session.
    /// </summary>
    public async Task<SleepSession> UpdateSleepSessionAsync(int id, DateTime startTime, DateTime? endTime)
    {
        using var context = _contextFactory.CreateDbContext();
        var session = await context.SleepSessions.FirstOrDefaultAsync(s => s.Id == id);
        
        if (session == null)
        {
            throw new InvalidOperationException($"Sleep session {id} not found");
        }

        // Normalize times to UTC
        session.StartTime = startTime.Kind == DateTimeKind.Local 
            ? startTime.ToUniversalTime() 
            : startTime;
        session.EndTime = endTime?.Kind == DateTimeKind.Local 
            ? endTime.Value.ToUniversalTime() 
            : endTime;
        session.UpdatedAt = DateTime.UtcNow;

        // Recalculate duration
        if (session.EndTime.HasValue)
        {
            session.DurationMinutes = (int)(session.EndTime.Value - session.StartTime).TotalMinutes;
        }
        else
        {
            session.DurationMinutes = null;
        }

        await context.SaveChangesAsync();

        _logger.LogInformation("SleepSessionService updated session {SessionId}", id);
        await _realTimeService.NotifySleepSessionChangedAsync(id, "SleepUpdated");

        return session;
    }

    /// <summary>
    /// Soft deletes a sleep session. If the session is currently active
    /// (EndTime is null), it is also ENDED at the moment of delete — setting
    /// EndTime, DurationMinutes, and flipping the SleepState singleton to
    /// Awake — so the dashboard doesn't keep claiming baby is asleep with no
    /// backing live session. Done in one transactional save.
    /// </summary>
    public async Task DeleteSleepSessionAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var session = await context.SleepSessions.FirstOrDefaultAsync(s => s.Id == id);
        if (session == null) return;

        var wasActive = session.EndTime == null;
        var now = DateTime.UtcNow;

        if (wasActive)
        {
            session.EndTime = now;
            session.DurationMinutes = (int)(now - session.StartTime).TotalMinutes;
        }

        session.IsDeleted = true;
        session.DeletedAt = now;
        session.UpdatedAt = now;
        await context.SaveChangesAsync();

        if (wasActive)
        {
            // Flip in-memory state to Awake so NowCard / dashboard catches up
            // immediately — without this the singleton lingers as "asleep"
            // pointing at a row that's no longer queryable.
            _sleepState.SetAwake();
        }

        _logger.LogInformation(
            "SleepSessionService deleted session {SessionId} (wasActive={WasActive})", id, wasActive);
        await _realTimeService.NotifyDataChanged();
        await _realTimeService.NotifySleepSessionChangedAsync(id, "SleepDeleted");
    }

    /// <summary>
    /// Detects overlapping sleep sessions for a given time range.
    /// </summary>
    /// <returns>List of overlapping sessions (excluding the specified session if provided).</returns>
    public async Task<List<SleepSession>> DetectOverlapsAsync(DateTime startTime, DateTime endTime, int? excludeSessionId = null)
    {
        using var context = _contextFactory.CreateDbContext();

        // Normalize times to UTC
        var utcStart = startTime.Kind == DateTimeKind.Local 
            ? startTime.ToUniversalTime() 
            : startTime;
        var utcEnd = endTime.Kind == DateTimeKind.Local 
            ? endTime.ToUniversalTime() 
            : endTime;

        var query = context.SleepSessions
            .Where(s => 
                // Check for overlap: session starts before our end and ends after our start
                s.StartTime < utcEnd &&
                (s.EndTime == null || s.EndTime > utcStart)
            );

        // Exclude the specified session (useful when updating)
        if (excludeSessionId.HasValue)
        {
            query = query.Where(s => s.Id != excludeSessionId.Value);
        }

        var overlaps = await query.OrderByDescending(s => s.StartTime).ToListAsync();
        
        if (overlaps.Any())
        {
            _logger.LogWarning("SleepSessionService detected {Count} overlapping sessions for {Start} to {End}",
                overlaps.Count, utcStart, utcEnd);
        }

        return overlaps;
    }

    /// <summary>
    /// Gets a single sleep session by ID.
    /// </summary>
    public async Task<SleepSession?> GetSessionByIdAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.SleepSessions.FirstOrDefaultAsync(s => s.Id == id);
    }

    /// <summary>
    /// Gets sleep sessions within a date range, optionally including soft-deleted records.
    /// </summary>
    public async Task<List<SleepSession>> GetSleepSessionsInRangeAsync(DateTime start, DateTime end, bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.SleepSessions.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.SleepSessions.AsQueryable();
        return await query
            .Where(s => s.StartTime >= start && s.StartTime <= end)
            .OrderByDescending(s => s.StartTime)
            .ToListAsync();
    }

    /// <summary>
    /// Restores a soft-deleted sleep session.
    /// </summary>
    public async Task RestoreSleepSessionAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var session = await context.SleepSessions
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .FirstOrDefaultAsync(s => s.Id == id);
        if (session == null) return;
        // Deleting one under way ended it at that moment, so undoing that has it under way again — unless another has begun since,
        // or it's too old to still be going (the window EndCurrentSleepSessionAsync uses).
        var underWay = session is { IsDeleted: true, DeletedAt: not null } && session.EndTime == session.DeletedAt
            && session.StartTime >= DateTime.UtcNow.AddHours(-24)
            && !await context.SleepSessions.AnyAsync(s => s.StartTime >= session.StartTime || s.EndTime == null);
        if (underWay)
        {
            session.EndTime = null;
            session.DurationMinutes = null;
        }

        session.IsDeleted = false;
        session.DeletedAt = null;
        session.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        if (underWay) _sleepState.SetSleeping(session.StartTime);
        _logger.LogInformation("SleepSessionService restored session {SessionId}", id);
        await _realTimeService.NotifySleepSessionChangedAsync(id, "SleepRestored");
    }
}
