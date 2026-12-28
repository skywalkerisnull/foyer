using Microsoft.EntityFrameworkCore;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Web;

namespace Tablinum.Upkeep;

/// <summary>What Tablinum tells phones about, and when.</summary>
public static class Reminders
{
    public static readonly NotificationKind JobDue = new("job_due", "A job is due",
        "Before the day it's due. Goes to whoever's job it is, or to everyone when it's anyone's.", Lead: new(1, new TimeOnly(17, 0)), GoodFor: TimeSpan.FromHours(12));

    /// <summary>Goes to phones alone: "Needs a look" has what to buy for as long as it's wanted.</summary>
    public static readonly NotificationKind BuyFirst = new("buy_first", "Something to buy for a job",
        "When there won't be enough of a filter, a battery or the like, with time to buy it.", Lead: new(7, new TimeOnly(9, 0)), GoodFor: TimeSpan.FromHours(12), ListedFor: TimeSpan.Zero);

    /// <summary>What a job is, to Foyer: in "Needs a look" and in what people are told of it.</summary>
    public static string About(string job) => $"job:{job}";

    /// <summary>Said ahead of its day it's another occasion than the day itself: cleared, the job is still on the list when it's due.</summary>
    public static string Occasion(DateOnly due, DateOnly today) => due > today ? $"{due.Iso()} ahead" : due.Iso();

    public static IReadOnlyList<NotificationKind> All { get; } = [JobDue, BuyFirst];

    /// <summary>One is still worth sending this long after its moment: Foyer may have been restarting.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromHours(12);

    public static bool IsTime(DateOnly due, NotificationLead lead, TimeZoneInfo zone, DateTimeOffset now) => At(due, lead, zone) is var at && at <= now && now < at + Grace;

    /// <summary>
    /// Whether to say what to buy. Stock can run short long after its moment, and it's worth saying until the day it's needed: then in the
    /// daytime, whatever hour that was found out.
    /// </summary>
    public static bool IsTimeToBuy(DateOnly needed, NotificationLead lead, TimeZoneInfo zone, DateTimeOffset now)
    {
        var (at, here) = (At(needed, lead, zone), TimeZoneInfo.ConvertTime(now, zone));
        return at <= now && DateOnly.FromDateTime(here.DateTime) <= needed && (now < at.AddHours(1) || here.Hour is >= 8 and < 20);
    }

    /// <summary>The moment, by the clock on the household's wall. A time the clocks skip is the one after.</summary>
    public static DateTimeOffset At(DateOnly due, NotificationLead lead, TimeZoneInfo zone)
    {
        var local = due.AddDays(-lead.DaysBefore).ToDateTime(lead.Time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}

public sealed class ReminderRound(TablinumDbContext db, INotifier notifier, HomeClock clock, Household household)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.Now;
        var (zone, today) = (clock.Zone, clock.Today);
        var people = (await household.PeopleAsync(ct)).Where(p => p.Subject is not null).ToDictionary(p => p.Subject!, p => p.Id);
        // Nobody is given longer than this.
        var last = today.AddDays(NotificationLead.MaxDays + 1);
        var sent = 0;

        var listeners = await notifier.ListenersAsync(TablinumModule.Id, Reminders.JobDue, ct);
        var jobs = await db.Jobs.AsNoTracking().Include(j => j.Thing).Where(j => j.NextDue >= today.AddDays(-1) && j.NextDue <= last).ToListAsync(ct);
        foreach (var job in listeners.Count == 0 ? [] : jobs)
        {
            var notice = new Notice($"{job.Name}: due {Text.Day(job.NextDue, today)}", job.Minutes > 0 ? $"{job.Thing.Name}, {Text.Minutes(job.Minutes)}." : $"{job.Thing.Name}.", $"/tablinum/upkeep/{job.Id}", $"job-{job.Id}", Reminders.About(job.Id.ToString()), Reminders.Occasion(job.NextDue, today));
            var before = sent;
            foreach (var to in Whose(listeners, job.PersonId))
            {
                if (await SendAsync(Reminders.JobDue, to, job.Id.ToString(), job.NextDue, notice)) sent++;
            }

            // Done while it was being said: whoever did it had nothing to withdraw yet.
            if (sent > before && !await db.Jobs.AnyAsync(j => j.Id == job.Id && j.NextDue == job.NextDue, ct)) await notifier.WithdrawAsync(TablinumModule.Id, notice.About!, ct: ct);
        }

        listeners = await notifier.ListenersAsync(TablinumModule.Id, Reminders.BuyFirst, ct);
        foreach (var (of, needed) in listeners.Count == 0 ? [] : await UpkeepGrpcService.ShortagesAsync(db, ct))
        {
            if (needed.By > last || needed.By < today) continue;
            var notice = new Notice($"Buy {needed.ShortBy} × {Text.InSentence(Text.Sized(of.Name, of.Size))}", $"{needed.For}, {Text.Day(needed.By, today)}.", "/tablinum/consumables", $"buy-{of.Id}");
            foreach (var to in listeners)
            {
                if (await SendAsync(Reminders.BuyFirst, to, of.Id.ToString(), needed.By, notice)) sent++;
            }
        }

        return sent;

        // One whose job it is and who has gone isn't replaced by everybody.
        IEnumerable<Listener> Whose(IReadOnlyList<Listener> all, Guid? person) => person is null ? all : all.Where(l => people.GetValueOrDefault(l.Subject) == person);

        // Remembered by the day it's for, so choosing another lead doesn't say it twice.
        async Task<bool> SendAsync(NotificationKind kind, Listener to, string about, DateOnly due, Notice notice) =>
            (kind == Reminders.BuyFirst ? Reminders.IsTimeToBuy(due, to.Lead ?? kind.Lead!, zone, now) : Reminders.IsTime(due, to.Lead ?? kind.Lead!, zone, now))
            && await notifier.SendOnceAsync(TablinumModule.Id, kind, to.Subject, about, new DateTimeOffset(due, TimeOnly.MinValue, TimeSpan.Zero), notice, ct);
    }
}

internal sealed class ReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, IConfiguration configuration, ILogger<ReminderWorker> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Push:Enabled", true)) return;
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync(TablinumModule.Id, "upkeep reminders", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<ReminderRound>().RunAsync(stoppingToken);
                    });
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(e, "Working out upkeep reminders failed; trying again next time.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
