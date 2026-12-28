using Microsoft.EntityFrameworkCore;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>
/// Tells whoever wants to know that something's ready to pick, on its day or as long before as they chose. Each planting is said once to each person, unless its day is
/// changed; Foyer remembers what's been sent.
/// </summary>
public sealed class ReadyNotices(PotagerDbContext db, INotifier notifier, GardenClock clock)
{
    public static NotificationKind Kind { get; } = new("ready", "Something's ready to pick", "On the day it's expected, or before.", Lead: new(0, new TimeOnly(8, 0)), GoodFor: TimeSpan.FromHours(12));

    /// <summary>What a planting that's ready is, to Foyer: in "Needs a look" and in what people are told of it.</summary>
    public static string About(string planting) => $"planting:{planting}";

    /// <summary>Said ahead of its day it's another occasion than the day itself: cleared, it's still on the list when it's ready.</summary>
    internal static string Occasion(DateOnly ready, DateOnly today) => ready.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + (ready > today ? " ahead" : "");

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var listeners = await notifier.ListenersAsync(PotagerModule.Id, Kind, ct);
        if (listeners.Count == 0) return 0;
        var (now, zone, today) = (clock.Now, clock.Zone, clock.Today);
        // One picked from already needs no telling.
        var soon = await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null && p.ReadyOn >= today.AddDays(-1) && p.ReadyOn <= today.AddDays(NotificationLead.MaxDays + 1) && !db.Harvests.Any(h => h.PlantingId == p.Id))
            .Select(p => new { p.Id, p.Plant.Name, Bed = (string?)p.Bed!.Name, ReadyOn = p.ReadyOn!.Value }).ToListAsync(ct);
        var sent = 0;
        foreach (var p in soon)
        {
            var before = sent;
            foreach (var to in listeners)
            {
                var lead = to.Lead ?? Kind.Lead!;
                var due = GardenClock.At(p.ReadyOn.AddDays(-lead.DaysBefore), lead.Time, zone);
                if (due > now || now - due > Kind.GoodFor) continue;
                var notice = new Notice(p.ReadyOn <= today ? $"{p.Name}: ready to pick" : $"{p.Name}: ready {JobRules.Day(p.ReadyOn, today)}", p.Bed is null ? "In the garden." : $"In {p.Bed}.", "/potager/jobs", $"ready-{p.Id}", About(p.Id.ToString()), Occasion(p.ReadyOn, today));
                // Remembered by its day, so another time or time zone for the reminder doesn't say it twice.
                if (await notifier.SendOnceAsync(PotagerModule.Id, Kind, to.Subject, p.Id.ToString(), new DateTimeOffset(p.ReadyOn, TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) sent++;
            }

            // Picked, finished or changed while it was being said: whoever did that had nothing to withdraw yet.
            if (sent > before && !await db.Plantings.AnyAsync(x => x.Id == p.Id && x.FinishedOn == null && x.ReadyOn == p.ReadyOn && !db.Harvests.Any(h => h.PlantingId == x.Id), ct)) await notifier.WithdrawAsync(PotagerModule.Id, About(p.Id.ToString()), ct: ct);
        }

        return sent;
    }
}

/// <summary>Looks every minute: people choose the time to the minute.</summary>
internal sealed class ReadyWorker(IServiceScopeFactory scopes, TimeProvider clock, IConfiguration configuration, ILogger<ReadyWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Push:Enabled", true)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync(PotagerModule.Id, "ready notices", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<ReadyNotices>().RunOnceAsync(stoppingToken);
                    });
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(e, "Working out what's ready failed; trying again next time.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
