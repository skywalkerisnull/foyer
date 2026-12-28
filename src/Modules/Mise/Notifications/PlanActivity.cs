using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Data;
using Mise.Server.Plans;

namespace Mise.Server.Notifications;

public enum PlanActivityKind { Suggested, Voted, Chosen }

/// <summary>Something someone did to the plan that the others hear about: who (their sign-in) did what to which meal, when.</summary>
public sealed record PlanActivity(PlanActivityKind What, Guid EntryId, string ActorSubject, string ActorName, DateTimeOffset At);

/// <summary>
/// Plan activity waiting to be sent. Handlers post to it after their transaction commits and carry on: it never fails or
/// slows the RPC, and <see cref="NotificationWorker"/> sends from its own scope. Lost on a restart, like a doorbell.
/// </summary>
public sealed class NotificationQueue
{
    private readonly Channel<PlanActivity> channel = Channel.CreateBounded<PlanActivity>(new BoundedChannelOptions(500)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
    });

    public void Post(PlanActivity activity) => channel.Writer.TryWrite(activity);

    public ChannelReader<PlanActivity> Reader => channel.Reader;
}

/// <summary>Sends one piece of plan activity to everyone who has plan activity on, except whoever did it.</summary>
public sealed class PlanActivityNotices(MiseDbContext db, Listeners listeners, IConfiguration configuration)
{
    public async Task<int> SendAsync(PlanActivity activity, CancellationToken ct)
    {
        var listening = await listeners.OfAsync(NotificationKinds.PlanActivity, ct);
        if (listening.Count == 0) return 0;
        var entry = await db.MealEntries.AsNoTracking().Include(m => m.Recipe).Include(m => m.Votes)
            .FirstOrDefaultAsync(m => m.Id == activity.EntryId, ct);
        if (entry is null) return 0;
        var actor = await db.People.AsNoTracking().Where(p => p.Subject == activity.ActorSubject).Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync(ct);
        var name = actor?.Name ?? FirstName(activity.ActorName);
        var title = entry.Recipe?.Title ?? entry.Title;
        var today = Weeks.LocalDate(activity.At, configuration);
        var when = NotificationRules.When(entry.Date, (MealSlot)entry.Slot, today);
        var votes = entry.Votes.Count;
        // One notification per meal slot: the latest news replaces what came before.
        var tag = $"plan-{Weeks.ToText(entry.Date)}-{entry.Slot}";
        var payload = activity.What switch
        {
            PlanActivityKind.Suggested => new Notice($"{name} suggested {title}", $"For {when}. Vote on the plan.", Url(entry), tag),
            PlanActivityKind.Voted => new Notice($"{name} voted for {title}", $"For {when}: {votes} {(votes == 1 ? "vote" : "votes")} so far.", Url(entry), tag),
            _ => new Notice($"{name} picked {title}", $"It's on the plan for {when}.", Url(entry), tag),
        };
        var sent = 0;
        foreach (var person in NotificationRules.Recipients([], listening.Keys, actor?.Id))
        {
            var subject = $"{activity.What}:{entry.Id}:{actor?.Id.ToString() ?? activity.ActorSubject}";
            if (await listeners.SendOnceAsync(listening[person], NotificationKinds.PlanActivity, subject, activity.At, payload, ct)) sent++;
        }

        return sent;
    }

    private static string Url(MealEntryEntity entry) => $"/mise/plan/{Weeks.ToText(Weeks.StartOf(entry.Date))}/day/{Weeks.ToText(entry.Date)}";

    private static string FirstName(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Someone";
}

/// <summary>
/// Sends notifications in the background: every 30 seconds whatever the <see cref="NotificationScheduler"/> finds due,
/// and plan activity as it's posted. Each run has a scope of its own; a failure is logged and the next run tries again.
/// </summary>
public sealed class NotificationWorker(IServiceScopeFactory scopes, NotificationQueue queue, TimeProvider clock, IConfiguration configuration,
    ILogger<NotificationWorker> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        configuration.GetValue("Push:Enabled", true) ? Task.WhenAll(TickAsync(stoppingToken), EventsAsync(stoppingToken)) : Task.CompletedTask;

    private async Task TickAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        while (await Next(timer, ct))
        {
            try
            {
                await Telemetry.RoundAsync(MiseModule.Id, "due notifications", async () =>
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<NotificationScheduler>().RunOnceAsync(clock.GetUtcNow(), ct);
                });
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Working out notifications failed; trying again next time");
            }
        }
    }

    private async Task EventsAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var activity in queue.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await Telemetry.RoundAsync(MiseModule.Id, "plan activity", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<PlanActivityNotices>().SendAsync(activity, ct);
                    });
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning(e, "Sending plan activity failed");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private static async Task<bool> Next(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
