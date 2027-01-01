using Microsoft.EntityFrameworkCore;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Web;

namespace Tablinum.Upkeep;

/// <summary>What Tablinum tells phones about, and when.</summary>
public static class Reminders
{
    // One is still worth sending this long after its moment: Foyer may have been restarting. How long it's listed doesn't follow it.
    private static readonly TimeSpan Usual = TablinumSettings.StillWorth.Usually();

    public static readonly NotificationKind JobDue = new("job_due", "A job is due",
        "Before the day it's due. Goes to whoever's job it is, or to everyone when it's anyone's.", Lead: new(1, new TimeOnly(17, 0)), GoodFor: Usual, ListedFor: Usual);

    /// <summary>When it comes is the home's choice (<see cref="TablinumSettings.VisitNotice"/>).</summary>
    public static readonly NotificationKind Booked = new("booked", "Somebody is coming to do a job",
        "Before the day it's booked for. Goes to whoever's job it is, or to everyone when it's anyone's.", GoodFor: Usual, ListedFor: Usual);

    public static readonly NotificationKind LowBattery = new("low_battery", "A battery is low",
        "When somebody says so. Goes to whoever's job it is to change it, or to everyone when it's anyone's.", GoodFor: Usual, ListedFor: Usual);

    /// <summary>Goes to phones alone: "Needs a look" has what to buy for as long as it's wanted.</summary>
    public static readonly NotificationKind BuyFirst = new("buy_first", "Something to buy for a job",
        "When there won't be enough of a filter, a battery or the like, with time to buy it.", Lead: new(7, new TimeOnly(9, 0)), GoodFor: Usual, ListedFor: TimeSpan.Zero);

    /// <summary>What a job is, to Foyer: in "Needs a look" and in what people are told of it.</summary>
    public static string About(string job) => $"job:{job}";

    public static IReadOnlyList<NotificationKind> All { get; } = [JobDue, Booked, LowBattery, BuyFirst, Bins.BinReminders.Out, Bins.BinReminders.In];

    public static bool IsTime(DateOnly due, NotificationLead lead, TimeZoneInfo zone, DateTimeOffset now, TimeSpan worth) => At(due, lead, zone) is var at && at <= now && now < at + worth;

    /// <summary>
    /// Whether to say what to buy. Stock can run short long after its moment, and it's worth saying until the day it's needed: then between
    /// <paramref name="from"/> and <paramref name="until"/>, whatever hour that was found out. From later than until goes past midnight; the same is any time.
    /// </summary>
    public static bool IsTimeToBuy(DateOnly needed, NotificationLead lead, TimeZoneInfo zone, DateTimeOffset now, TimeOnly from, TimeOnly until)
    {
        var (at, here) = (At(needed, lead, zone), TimeZoneInfo.ConvertTime(now, zone));
        return at <= now && DateOnly.FromDateTime(here.DateTime) <= needed && (now < at.AddHours(1) || from == until || TimeOnly.FromDateTime(here.DateTime).IsBetween(from, until));
    }

    /// <summary>The moment, by the clock on the household's wall. A time the clocks skip is the one after.</summary>
    public static DateTimeOffset At(DateOnly due, NotificationLead lead, TimeZoneInfo zone)
    {
        var local = due.AddDays(-lead.DaysBefore).ToDateTime(lead.Time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}

public sealed class ReminderRound(TablinumDbContext db, INotifier notifier, HomeClock clock, ISettings settings)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.Now;
        var (zone, today) = (clock.Zone, clock.Today);
        // Nobody is given longer than this.
        var last = today.AddDays(NotificationLead.MaxDays + 1);
        var sent = 0;
        var worth = settings.Get(TablinumSettings.StillWorth, Whom.Platform);

        var listeners = await notifier.ListenersAsync(TablinumModule.Id, Reminders.JobDue, ct);
        // One that's booked is on another day, and a battery that's low is said once, below.
        var jobs = await db.Jobs.AsNoTracking().Include(j => j.Thing).Where(j => j.NextDue >= today.AddDays(-1) && j.NextDue <= last && !j.ForBattery && !j.Bookings.Any(b => b.WorkId == null)).ToListAsync(ct);
        foreach (var job in listeners.Count == 0 ? [] : jobs)
        {
            var notice = new Notice($"{job.Name}: due {Text.Day(job.NextDue!.Value, today)}", job.Minutes > 0 ? $"{Where(job)}, {Text.Minutes(job.Minutes)}." : $"{Where(job)}.", $"/tablinum/upkeep/{job.Id}", $"job-{job.Id}", Reminders.About(job.Id.ToString()), AttentionItem.When(job.NextDue.Value, today));
            var before = sent;
            foreach (var to in Whose(listeners, job.PersonId))
            {
                if (await SendAsync(Reminders.JobDue, to, job.Id.ToString(), job.NextDue.Value, notice)) sent++;
            }

            // Done while it was being said: whoever did it had nothing to withdraw yet.
            if (sent > before && !await db.Jobs.AnyAsync(j => j.Id == job.Id && j.NextDue == job.NextDue && !j.Bookings.Any(b => b.WorkId == null), ct)) await notifier.WithdrawAsync(TablinumModule.Id, notice.About!, ct: ct);
        }

        listeners = await notifier.ListenersAsync(TablinumModule.Id, Reminders.Booked, ct);
        var ahead = new NotificationLead(settings.Get(TablinumSettings.VisitNotice), settings.Get(TablinumSettings.VisitNoticeAt));
        var visits = await db.Bookings.AsNoTracking().Include(b => b.Trade).Include(b => b.Job).ThenInclude(j => j.Thing).Where(b => b.WorkId == null && b.On >= today && b.On <= last).ToListAsync(ct);
        foreach (var visit in listeners.Count == 0 ? [] : visits)
        {
            var job = visit.Job;
            // It's no use once they've been.
            if (!Reminders.IsTime(visit.On, ahead, zone, now, worth)) continue;
            var before = sent;
            foreach (var to in Whose(listeners, job.PersonId))
            {
                using var _ = Wording.For(settings, Whom.Person(to.Subject));
                var times = Text.Times(visit.From, visit.Until);
                string[] said = [Where(job), visit.Trade?.Name ?? "", visit.Note.ReplaceLineEndings(" ")];
                var notice = new Notice($"{job.Name}: {Text.Day(visit.On, today)}{(times.Length > 0 ? $", {times}" : "")}", $"{string.Join(". ", said.Where(s => s.Length > 0)).TrimEnd('.')}.", $"/tablinum/upkeep/{job.Id}", $"job-{job.Id}", Reminders.About(job.Id.ToString()), $"{AttentionItem.When(visit.On, today)} booked");
                // Moved to another time of the same day, it's said again.
                if (await notifier.SendOnceAsync(TablinumModule.Id, Reminders.Booked with { GoodFor = worth }, to.Subject, job.Id.ToString(), new DateTimeOffset(visit.On, visit.From ?? TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) sent++;
            }

            if (sent > before && !await db.Bookings.AnyAsync(b => b.Id == visit.Id && b.WorkId == null && b.On == visit.On && b.From == visit.From, ct)) await notifier.WithdrawAsync(TablinumModule.Id, Reminders.About(job.Id.ToString()), ct: ct);
        }

        listeners = await notifier.ListenersAsync(TablinumModule.Id, Reminders.LowBattery, ct);
        foreach (var job in listeners.Count == 0 ? [] : await db.Jobs.AsNoTracking().Include(j => j.Thing).Where(j => j.ForBattery && j.NextDue != null && j.CreatedAt > now - worth).ToListAsync(ct))
        {
            var notice = new Notice($"Low battery: {job.Place}", $"{job.Thing?.Name}.", $"/tablinum/upkeep/{job.Id}", $"job-{job.Id}", Reminders.About(job.Id.ToString()), AttentionItem.When(job.NextDue!.Value, today));
            var before = sent;
            foreach (var to in Whose(listeners, job.PersonId))
            {
                if (await notifier.SendOnceAsync(TablinumModule.Id, Reminders.LowBattery with { GoodFor = worth }, to.Subject, job.Id.ToString(), job.CreatedAt, notice, ct)) sent++;
            }

            if (sent > before && !await db.Jobs.AnyAsync(j => j.Id == job.Id && j.NextDue != null, ct)) await notifier.WithdrawAsync(TablinumModule.Id, notice.About!, ct: ct);
        }

        listeners = await notifier.ListenersAsync(TablinumModule.Id, Reminders.BuyFirst, ct);
        foreach (var (of, needed) in listeners.Count == 0 ? [] : await UpkeepGrpcService.ShortagesAsync(db, spare: false, ct))
        {
            if (needed.By is not { } by || by > last || by < today) continue;
            var notice = new Notice($"Buy {needed.ShortBy} × {Text.InSentence(Text.Sized(of.Name, of.Size))}", $"{needed.For}, {Text.Day(by, today)}.", "/tablinum/consumables", $"buy-{of.Id}");
            foreach (var to in listeners)
            {
                if (await SendAsync(Reminders.BuyFirst, to, of.Id.ToString(), by, notice)) sent++;
            }
        }

        return sent;

        static string Where(JobEntity job) => Text.For(job.Thing?.Name, job.Place);

        // One whose job it is and who has gone, or has it off, isn't replaced by everybody.
        IEnumerable<Listener> Whose(IReadOnlyList<Listener> all, Guid? person) => person is null ? all : all.Where(l => l.PersonId == person);

        // Remembered by the day it's for, so choosing another lead doesn't say it twice.
        async Task<bool> SendAsync(NotificationKind kind, Listener to, string about, DateOnly due, Notice notice) =>
            (kind == Reminders.BuyFirst
                ? Reminders.IsTimeToBuy(due, to.Lead ?? kind.Lead!, zone, now, settings.Get(TablinumSettings.LateFrom, Whom.Person(to.Subject)), settings.Get(TablinumSettings.LateUntil, Whom.Person(to.Subject)))
                : Reminders.IsTime(due, to.Lead ?? kind.Lead!, zone, now, worth))
            && await notifier.SendOnceAsync(TablinumModule.Id, kind with { GoodFor = worth }, to.Subject, about, new DateTimeOffset(due, TimeOnly.MinValue, TimeSpan.Zero), notice, ct);
    }
}

internal sealed class ReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ISettings settings, ILogger<ReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(settings.Get(TablinumSettings.RemindersLook, Whom.Platform), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                timer.Period = settings.Get(TablinumSettings.RemindersLook, Whom.Platform);
                try
                {
                    await Telemetry.RoundAsync(TablinumModule.Id, "upkeep reminders", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<ReminderRound>().RunAsync(stoppingToken);
                        await scope.ServiceProvider.GetRequiredService<Bins.BinRound>().RunAsync(stoppingToken);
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
