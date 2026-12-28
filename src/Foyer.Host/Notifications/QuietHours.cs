using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>
/// Hours when a phone isn't sent anything (ADR-0019). What's said meanwhile is on the list under the bell as ever, and when they end one notification says how much there was. By the person's own clock.
/// A kind that can't wait, such as a timer that's running or a medicine, says so (<see cref="NotificationKind.AnyHour"/>) and is always sent.
/// </summary>
internal static class QuietHours
{
    public static Setting<bool> On { get; } =
        Setting.Flag("home.quiet", "Home:Quiet", "Quiet hours", "Nothing is sent to phones between the two times below but timers and medicines. It waits under the bell, and you're told once afterwards.", on: false)
            with { Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Quiet hours", Everyday = true };

    public static Setting<TimeOnly> From { get; } =
        Setting.TimeOfDay("home.quiet_from", "Home:QuietFrom", "Quiet from", "When quiet hours begin.", new(21, 0)) with { Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Quiet hours", Everyday = true };

    public static Setting<TimeOnly> Until { get; } =
        Setting.TimeOfDay("home.quiet_until", "Home:QuietUntil", "Quiet until", "When they end. The same time as they begin is never.", new(7, 0)) with { Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Quiet hours", Everyday = true };

    public static IReadOnlyList<Setting> All { get; } = [On, From, Until];

    /// <summary>What's sent as they end: not a choice of its own, as whoever turns quiet hours on is told of it there.</summary>
    internal static readonly NotificationKind Over = new("quiet_over", "After quiet hours", "How much there was while it was quiet.", GoodFor: TimeSpan.FromHours(6), ListedFor: TimeSpan.Zero);

    /// <summary>Whether a time of day is in them. They may go over midnight.</summary>
    public static bool Holds(TimeOnly from, TimeOnly until, TimeOnly at) => from < until ? at >= from && at < until : from > until && (at >= from || at < until);

    /// <summary>The last that have ended by now: when they began and ended. Null when they never are.</summary>
    public static (DateTimeOffset From, DateTimeOffset Until)? LastOver(TimeOnly from, TimeOnly until, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (from == until) return null;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (At(day, until, zone) > now) day = day.AddDays(-1);
        return (At(from < until ? day : day.AddDays(-1), from, zone), At(day, until, zone));
    }

    // One that a clock put forward skips is the first there is after it.
    private static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    public static bool IsNow(SettingsReader settings, Guid person, DateTimeOffset now, TimeZoneInfo zone) => settings.Get(On, person)
        && Holds(settings.Get(From, person), settings.Get(Until, person), TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
}

/// <summary>Says once to each person, when their quiet hours end, how much there was that's still to be seen. The front's work.</summary>
internal sealed class AfterQuiet(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AfterQuiet> log) : BackgroundService
{
    /// <summary>How late it may still be said, when Foyer was off as they ended.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromHours(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync("home", "after quiet hours", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await RunAsync(scope.ServiceProvider, clock.GetUtcNow(), stoppingToken);
                    });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogWarning(e, "Couldn't say what there was in quiet hours; trying again in a minute");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    internal static async Task RunAsync(IServiceProvider services, DateTimeOffset now, CancellationToken ct)
    {
        var (db, settings, zones) = (services.GetRequiredService<HomeDbContext>(), services.GetRequiredService<SettingsReader>(), services.GetRequiredService<IZones>());
        // Most homes have none, and then nothing is read.
        if (!settings.Get(QuietHours.On) && !settings.Kept.Rows.Any(r => r.Setting == QuietHours.On.Id && r.Says.Value == "true")) return;
        var (notifier, modules, features) = (services.GetRequiredService<Notifier>(), services.GetRequiredService<ModuleSet>(), services.GetRequiredService<IFeatures>());
        var parts = await services.GetRequiredService<PartsStore>().AllAsync(ct);
        var people = await db.People.AsNoTracking().Where(p => p.Subject != null && db.PushDevices.Any(d => d.PersonId == p.Id && d.Enabled)).Select(p => new { p.Id, p.Subject, p.SignedInAsAdult }).ToListAsync(ct);
        foreach (var person in people.Where(p => settings.Get(QuietHours.On, p.Id)))
        {
            if (QuietHours.LastOver(settings.Get(QuietHours.From, person.Id), settings.Get(QuietHours.Until, person.Id), now, await zones.OfAsync(person.Subject!, ct)) is not var (from, until) || now - until > Late) continue;
            var said = await db.Notices.AsNoTracking().Where(n => n.PersonId == person.Id && n.At >= from && n.At < until && n.Until > now).Select(n => new { n.Part, n.Kind }).ToListAsync(ct);
            if (said.Count == 0) continue;
            var letIn = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id).ToDictionaryAsync(a => a.What, a => a.Allowed, ct);
            var held = said.Where(n => parts.GetValueOrDefault(n.Part) is { On: true } part && Notifier.MayOpen(part, person.SignedInAsAdult, letIn.TryGetValue(n.Part, out var allowed) ? allowed : null)
                && modules.Known.First(m => m.Id == n.Part).Notifications?.FirstOrDefault(k => k.Id == n.Kind) is { AnyHour: false } kind && (kind.Feature is not { } needs || features.On(needs))
                && settings.Get(NotificationSettings.IsOn(Notifier.Key(n.Part, kind), kind), person.Id)).ToList();
            if (held.Count == 0) continue;
            // Claimed first, as every notification is, so it's said once.
            var key = Notifier.Key(ModuleSet.Home, QuietHours.Over);
            if (await db.Database.ExecuteSqlAsync($"INSERT INTO home.notifications_sent (person_id, kind, about, due_at, sent_at) VALUES ({person.Id}, {key}, {"quiet"}, {until}, {now}) ON CONFLICT DO NOTHING", ct) == 0) continue;
            await notifier.SendAsync(person.Id, ModuleSet.Home, QuietHours.Over, new("While it was quiet", held.Count == 1 ? "There's 1 thing to see." : $"There are {held.Count} things to see.", "/attention", "quiet-over"), null,
                held.All(n => parts[n.Part] is { } part && (part.NoChildren || part.AdultsOnly && !letIn.ContainsKey(n.Part))), ct);
        }
    }
}
