using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Notifications;

/// <summary>How the scheduler tells people what it finds due.</summary>
public interface ITells
{
    /// <returns>Whether this was the first time.</returns>
    Task<bool> SendOnceAsync(Listener to, NotificationKind kind, string about, DateTimeOffset due, Notice notice, CancellationToken ct);

    Task WithdrawAsync(string about, string? occasion = null);
}

/// <summary>As now, and for the trial it's noted that this was found due.</summary>
public sealed class TellsPeople(Listeners listeners, ReminderTrial trial) : ITells
{
    public async Task<bool> SendOnceAsync(Listener to, NotificationKind kind, string about, DateTimeOffset due, Notice notice, CancellationToken ct)
    {
        var sent = await listeners.SendOnceAsync(to, kind, about, due, notice, ct);
        await trial.FoundAsync(byNew: false, to.Subject, kind.Id, about, due, ct);
        return sent;
    }

    public Task WithdrawAsync(string about, string? occasion = null) => listeners.WithdrawAsync(about, occasion);
}

/// <summary>Tells nobody and withdraws nothing: it's only noted.</summary>
public sealed class OnlyNotes(ReminderTrial trial) : ITells
{
    public async Task<bool> SendOnceAsync(Listener to, NotificationKind kind, string about, DateTimeOffset due, Notice notice, CancellationToken ct)
    {
        await trial.FoundAsync(byNew: true, to.Subject, kind.Id, about, due, ct);
        return false;
    }

    public Task WithdrawAsync(string about, string? occasion = null) => Task.CompletedTask;
}

/// <summary>
/// For a week, Mise's reminders are worked out both ways (ADR-0030): every half minute by <see cref="NotificationWorker"/>, which sends them, and when they're due by <see cref="Reminders"/>, which sends nothing. Each notes
/// when it first found one due, and <see cref="RemindersCompared"/> says in the log what only one of them found, or the new one found later. When it's over the worker's timer goes, and this with its table.
/// </summary>
public sealed class ReminderTrial(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ReminderTrial> log)
{
    /// <summary>By when both have looked: the old way's longest setting is two minutes.</summary>
    private static readonly TimeSpan Both = TimeSpan.FromMinutes(5), Kept = TimeSpan.FromDays(21);
    /// <summary>Found this much after the old way, it's late.</summary>
    internal static readonly TimeSpan Late = TimeSpan.FromSeconds(10);
    // The old way finds the same one again every half minute for as long as it's worth saying.
    private readonly ConcurrentDictionary<(Guid Home, bool ByNew, string Subject, string Kind, string About, DateTimeOffset Due), DateTimeOffset> noted = new();

    /// <summary>Never in the way of a reminder: what goes wrong here is only logged.</summary>
    public async Task FoundAsync(bool byNew, string subject, string kind, string about, DateTimeOffset due, CancellationToken ct)
    {
        var (now, key) = (clock.GetUtcNow(), (CurrentHome.Id, byNew, subject, kind, about, due));
        if (!noted.TryAdd(key, now)) return;
        foreach (var old in noted.Where(n => now - n.Value > TimeSpan.FromDays(2)).Select(n => n.Key).ToList()) noted.TryRemove(old, out _);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>();
            var at = due.ToUniversalTime();
            await db.InsertMissingAsync(new ReminderTrialEntity { Subject = subject, Kind = kind, About = about, DueAt = at, SeenAt = now }, ct);
            // The first time is what counts, after a restart too. One that was already compared is compared again.
            var row = db.ReminderTrials.Where(r => r.Subject == subject && r.Kind == kind && r.About == about && r.DueAt == at);
            if (byNew) await row.Where(r => r.NewAt == null).ExecuteUpdateAsync(r => r.SetProperty(x => x.NewAt, now).SetProperty(x => x.Outcome, (short?)null), ct);
            else await row.Where(r => r.OldAt == null).ExecuteUpdateAsync(r => r.SetProperty(x => x.OldAt, now).SetProperty(x => x.Outcome, (short?)null), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            noted.TryRemove(key, out _);
            log.LogWarning("Couldn't note a reminder for the trial: {Why}", e.GetType().Name);
        }
    }

    /// <summary>Compares what both have had time to find, and says what differs: which kind and what it's about, by id, and no words of it.</summary>
    /// <returns>How many were compared, and how many of them differ.</returns>
    public async Task<(int Compared, int Differ)> CompareAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>();
        var now = clock.GetUtcNow();
        var (ready, over) = (now - Both, now - Kept);
        await db.ReminderTrials.Where(r => r.SeenAt < over).ExecuteDeleteAsync(ct);
        var rows = await db.ReminderTrials.Where(r => r.Outcome == null && r.SeenAt <= ready).OrderBy(r => r.SeenAt).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.Outcome = Of(row);
            if (row.Outcome == ReminderTrialEntity.Same) continue;
            log.LogWarning("Reminders differ: {Kind} about {About}, for {Due:O}, {What}. The old way found it at {Old:O}, the new at {New:O}", row.Kind, row.About, row.DueAt,
                row.Outcome switch { ReminderTrialEntity.OnlyOld => "only the old way found it", ReminderTrialEntity.OnlyNew => "only the new way found it", _ => "the new way was late" }, row.OldAt, row.NewAt);
        }

        await db.SaveChangesAsync(ct);
        var differ = rows.Count(r => r.Outcome != ReminderTrialEntity.Same);
        if (rows.Count > 0) log.LogInformation("Reminders compared: {Count}, of which {Differ} differ", rows.Count, differ);
        return (rows.Count, differ);
    }

    internal static short Of(ReminderTrialEntity row) => (row.OldAt, row.NewAt) switch
    {
        ({ } old, { } found) => found - old > Late ? ReminderTrialEntity.NewLate : ReminderTrialEntity.Same,
        (_, null) => ReminderTrialEntity.OnlyOld,
        _ => ReminderTrialEntity.OnlyNew,
    };
}

/// <summary>Mise's timed reminders, worked out when they're due. While it's tried it tells nobody (<see cref="ReminderTrial"/>).</summary>
public sealed class Reminders(NotificationScheduler scheduler, ReminderTrial trial) : IDueWork
{
    public string Part => MiseModule.Id;
    public string Name => "reminders";

    /// <summary>A list that's ticked off, or a cook that's under way, changes something every few seconds.</summary>
    public TimeSpan Rest => TimeSpan.FromSeconds(3);

    public Task RunAsync(Moments moments, CancellationToken ct) => scheduler.RunAsync(moments, new OnlyNotes(trial), ct);
}

/// <summary>Once an hour, as long as the trial goes on.</summary>
public sealed class RemindersCompared(ReminderTrial trial) : IDueWork
{
    public string Part => MiseModule.Id;
    public string Name => "reminders-compared";
    public bool IsTidy => true;

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        await trial.CompareAsync(ct);
        moments.LookAgainAt(moments.Now.AddHours(1));
    }
}
