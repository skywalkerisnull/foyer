using Feeding.Data;
using Foyer;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services;

/// <summary>
/// Whether each child is asleep and since when, kept in memory. Read again from the database when any program changes something
/// (<see cref="ReloadAsync"/>), a home at a time, and set by <c>SleepSessionService</c> as a sleep starts or ends. What's asked and set is the child's whom the work is about.
/// </summary>
public class SleepStateSingleton(IDbContextFactory<FeedingContext> contextFactory) : IKeptInMemory
{
    private readonly object _lockObject = new();
    /// <summary>By home, so that reading one again leaves the others as they are.</summary>
    private readonly Dictionary<(Guid Home, int Baby), DateTime> _asleepSince = [];

    /// <summary>Raised when any child's sleep state OR start time changes.</summary>
    public event EventHandler? OnSleepStateChanged;

    /// <summary>Loads it when the program starts. If that fails, everyone's awake.</summary>
    public async Task InitializeAsync()
    {
        try
        {
            await ReloadAsync(CancellationToken.None);
        }
        catch
        {
            Set([]);
        }
    }

    /// <summary>Reads every child's of this home again, out of any request, raising <see cref="OnSleepStateChanged"/> if one differs.</summary>
    public async Task ReloadAsync(CancellationToken ct)
    {
        using var all = WhoseRecords.Everyone();
        using var context = contextFactory.CreateDbContext();
        // As SleepSessionService.EndCurrentSleepSessionAsync: one started more than a day ago was only never ended.
        var freshnessThreshold = DateTime.UtcNow.AddHours(-24);
        var asleep = await context.SleepSessions.Where(s => s.EndTime == null && !s.IsDeleted && s.StartTime >= freshnessThreshold)
            .GroupBy(s => s.BabyId).Select(s => new { Baby = s.Key, Start = s.Max(x => x.StartTime) }).ToDictionaryAsync(s => s.Baby, s => Utc(s.Start), ct);
        Set(asleep);
    }

    private void Set(Dictionary<int, DateTime> asleep)
    {
        var home = CurrentHome.Id;
        bool changed;
        lock (_lockObject)
        {
            var were = _asleepSince.Keys.Where(k => k.Home == home).ToList();
            changed = were.Count != asleep.Count || asleep.Any(a => !_asleepSince.TryGetValue((home, a.Key), out var since) || since != a.Value);
            foreach (var was in were) _asleepSince.Remove(was);
            foreach (var (baby, since) in asleep) _asleepSince[(home, baby)] = since;
        }

        if (changed) OnSleepStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool IsCurrentlySleeping => CurrentStartTimeUtc is not null;

    /// <summary>When the sleep under way started, or null when awake.</summary>
    public DateTime? CurrentStartTimeUtc
    {
        get
        {
            lock (_lockObject) return _asleepSince.TryGetValue((CurrentHome.Id, WhoseRecords.Baby), out var since) ? since : null;
        }
    }

    /// <summary>Asleep since then, or since now. Nothing happens when that's known already.</summary>
    public void SetSleeping(DateTime? startTimeUtc = null)
    {
        var (baby, start) = ((CurrentHome.Id, WhoseRecords.Baby), Utc(startTimeUtc ?? DateTime.UtcNow));
        bool changed;
        lock (_lockObject)
        {
            changed = !_asleepSince.TryGetValue(baby, out var since) || since != start;
            _asleepSince[baby] = start;
        }

        if (changed) OnSleepStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetAwake()
    {
        var baby = (CurrentHome.Id, WhoseRecords.Baby);
        bool changed;
        lock (_lockObject) changed = _asleepSince.Remove(baby);
        if (changed) OnSleepStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>For callers that only know "asleep or awake". Prefer <see cref="SetSleeping(DateTime?)"/>.</summary>
    public void UpdateState(bool isAsleep)
    {
        if (isAsleep) SetSleeping();
        else SetAwake();
    }

    private static DateTime Utc(DateTime at) => at.Kind == DateTimeKind.Utc ? at : DateTime.SpecifyKind(at, DateTimeKind.Utc);
}
