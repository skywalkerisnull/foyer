using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Data;
using Mise.Server.Plans;

namespace Mise.Server.Notifications;

/// <summary>Kept as its number (<see cref="PlanNewsEntity"/>), so none of them changes.</summary>
public enum PlanActivityKind { Suggested = 1, Voted = 2, Chosen = 3 }

/// <summary>
/// Tells the others what was done to the plan, soon after it was saved. Each piece is a row that was saved with the change, so a stop loses none, and it goes once it's been told: whoever was told already isn't
/// told again. What's older than it's worth (<see cref="MiseSettings.PlanNewsWorth"/>) goes untold.
/// </summary>
public sealed class PlanNews(MiseDbContext db, PlanActivityNotices notices, ISettings settings, ILogger<PlanNews> log) : IDueWork
{
    public string Part => MiseModule.Id;
    public string Name => "plan-news";

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        var late = moments.Now - settings.Get(MiseSettings.PlanNewsWorth);
        await db.PlanNews.Where(n => n.At < late).ExecuteDeleteAsync(ct);
        Exception? failed = null;
        foreach (var news in await db.PlanNews.AsNoTracking().OrderBy(n => n.At).ThenBy(n => n.Id).ToListAsync(ct))
        {
            try
            {
                await notices.SendAsync(news, ct);
                await db.PlanNews.Where(n => n.Id == news.Id).ExecuteDeleteAsync(ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // The next may go all the same.
                log.LogWarning(e, "Telling of something on the plan failed");
                failed = e;
            }
        }

        // Tried again in a minute, then after longer, for as long as it's worth it.
        if (failed is not null) throw new InvalidOperationException("Not all of the plan's news was told.", failed);
    }
}

/// <summary>Sends one piece of plan activity to everyone who has plan activity on, except whoever did it.</summary>
public sealed class PlanActivityNotices(MiseDbContext db, Listeners listeners, ISettings settings, IZones zones)
{
    public async Task<int> SendAsync(PlanNewsEntity activity, CancellationToken ct)
    {
        var kind = NotificationKinds.PlanActivity with { GoodFor = settings.Get(MiseSettings.PlanNewsWorth) };
        var listening = await listeners.OfAsync(kind, ct);
        if (listening.Count == 0) return 0;
        var entry = await db.MealEntries.AsNoTracking().Include(m => m.Recipe).Include(m => m.Votes)
            .FirstOrDefaultAsync(m => m.Id == activity.EntryId, ct);
        if (entry is null) return 0;
        var actor = await db.People.AsNoTracking().Where(p => p.Subject == activity.ActorSubject).Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync(ct);
        var name = actor?.Name ?? FirstName(activity.ActorName);
        var title = PizzaRules.TitleOf(entry);
        var today = Weeks.LocalDate(activity.At, zones);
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
            if (await listeners.SendOnceAsync(listening[person], kind, subject, activity.At, payload, ct)) sent++;
        }

        return sent;
    }

    private static string Url(MealEntryEntity entry) => $"/mise/plan/{Weeks.ToText(entry.Date)}/day/{Weeks.ToText(entry.Date)}";

    private static string FirstName(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Someone";
}

/// <summary>
/// Sends notifications in the background: every so often (<see cref="MiseSettings.NoticesLook"/>) whatever the <see cref="NotificationScheduler"/> finds due.
/// Each run has a scope of its own; a failure is logged and the next run tries again.
/// </summary>
public sealed class NotificationWorker(IServiceScopeFactory scopes, TimeProvider clock, ISettings settings, ILogger<NotificationWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => TickAsync(stoppingToken);

    private async Task TickAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(settings.Get(MiseSettings.NoticesLook), clock);
        while (await Next(timer, ct))
        {
            timer.Period = settings.Get(MiseSettings.NoticesLook);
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
