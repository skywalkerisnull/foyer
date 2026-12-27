using Feeding.Data;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services;

/// <summary>
/// Singleton service that tracks the current sleep state in memory.
/// Single source of truth for any UI that needs to know "is baby asleep?" or
/// "when did this sleep start?" — both NowCard and SleepSheet bind to this
/// instead of hitting the DB on every refresh.
///
/// Synchronised with the DB on startup via <see cref="InitializeAsync"/>;
/// mutated via <see cref="SetSleeping"/> / <see cref="SetAwake"/> from
/// <c>SleepSessionService</c> whenever a session starts or ends, regardless of
/// which circuit triggered the change.
/// </summary>
public class SleepStateSingleton : IKeptInMemory
{
    private bool _isCurrentlySleeping;
    private DateTime? _currentStartTimeUtc;
    private readonly object _lockObject = new();
    private readonly IDbContextFactory<FeedingContext> _contextFactory;

    /// <summary>Raised when sleep state OR start time changes.</summary>
    public event EventHandler? OnSleepStateChanged;

    public SleepStateSingleton(IDbContextFactory<FeedingContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <summary>
    /// Loads the current sleep state + start time from the DB on startup.
    /// </summary>
    public async Task InitializeAsync()
    {
        try
        {
            var active = await FindActiveAsync(CancellationToken.None);

            lock (_lockObject)
            {
                _isCurrentlySleeping = active is not null;
                _currentStartTimeUtc = active is DateTime dt
                    ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
                    : (DateTime?)null;
            }
        }
        catch
        {
            // If init fails, default to awake / no start.
            lock (_lockObject)
            {
                _isCurrentlySleeping = false;
                _currentStartTimeUtc = null;
            }
        }
    }

    /// <summary>Reads the state again after another program changed it, raising <see cref="OnSleepStateChanged"/> if it differs.</summary>
    public async Task ReloadAsync(CancellationToken ct)
    {
        if (await FindActiveAsync(ct) is { } start) SetSleeping(start);
        else SetAwake();
    }

    private async Task<DateTime?> FindActiveAsync(CancellationToken ct)
    {
        using var context = _contextFactory.CreateDbContext();
        // 24h freshness window — same safeguard used by
        // SleepSessionService.EndCurrentSleepSessionAsync. Stops ancient
        // never-ended orphans (months-old sessions whose EndTime was
        // never set) from making the dashboard claim "asleep" forever
        // on every container restart.
        var freshnessThreshold = DateTime.UtcNow.AddHours(-24);
        return await context.SleepSessions
            .Where(s => s.EndTime == null && !s.IsDeleted && s.StartTime >= freshnessThreshold)
            .OrderByDescending(s => s.StartTime)
            .Select(s => (DateTime?)s.StartTime)
            .FirstOrDefaultAsync(ct);
    }

    public bool IsCurrentlySleeping
    {
        get
        {
            lock (_lockObject) return _isCurrentlySleeping;
        }
    }

    /// <summary>
    /// UTC start time of the currently-active sleep session, or null when awake.
    /// Subscribe to <see cref="OnSleepStateChanged"/> to react to changes.
    /// </summary>
    public DateTime? CurrentStartTimeUtc
    {
        get
        {
            lock (_lockObject) return _currentStartTimeUtc;
        }
    }

    /// <summary>
    /// Mark baby as sleeping with a specific session start (UTC). If startTimeUtc
    /// is null, defaults to now. No-op if state + start time are unchanged.
    /// </summary>
    public void SetSleeping(DateTime? startTimeUtc = null)
    {
        var start = (startTimeUtc ?? DateTime.UtcNow);
        if (start.Kind != DateTimeKind.Utc) start = DateTime.SpecifyKind(start, DateTimeKind.Utc);

        bool changed;
        lock (_lockObject)
        {
            changed = !_isCurrentlySleeping || _currentStartTimeUtc != start;
            _isCurrentlySleeping = true;
            _currentStartTimeUtc = start;
        }

        if (changed) OnSleepStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetAwake()
    {
        bool changed;
        lock (_lockObject)
        {
            changed = _isCurrentlySleeping || _currentStartTimeUtc is not null;
            _isCurrentlySleeping = false;
            _currentStartTimeUtc = null;
        }

        if (changed) OnSleepStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Generic state update kept for callers that only know "asleep / awake"
    /// without a start time. Prefer <see cref="SetSleeping(DateTime?)"/>.
    /// </summary>
    public void UpdateState(bool isAsleep)
    {
        if (isAsleep) SetSleeping();
        else SetAwake();
    }
}
