using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>
/// Hours when a phone isn't sent anything (ADR-0019). What's said meanwhile is on the list under the bell as ever, and when they end one notification says how much there was. By the person's own clock.
/// A kind that can't wait, such as a timer that's running, a medicine or a frost, says so (<see cref="NotificationKind.AnyHour"/>) and is always sent.
/// </summary>
internal static class QuietHours
{
    public static Setting<bool> On { get; } =
        Setting.Flag("home.quiet", "Home:Quiet", "Quiet hours", "Nothing is sent to phones between the two times below but what can't wait, such as a timer, a medicine or a meal's start. The rest waits under the bell, and you're told once afterwards.", on: false)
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

    public static bool IsNow(SettingsReader settings, Guid person, DateTimeOffset now, TimeZoneInfo zone) => settings.Get(On, person)
        && Holds(settings.Get(From, person), settings.Get(Until, person), TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
}

/// <summary>
/// Says once to each person how much was held back, once it isn't quiet for them any more: they ended, were turned off part-way or were moved. The front's work.
/// </summary>
internal sealed class AfterQuiet(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AfterQuiet> log) : BackgroundService
{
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

    /// <param name="Item">Null when it was only ever for their phone.</param>
    internal sealed record Held(string Kind, string? Item);

    internal static async Task RunAsync(IServiceProvider services, DateTimeOffset now, CancellationToken ct)
    {
        var (db, settings, zones) = (services.GetRequiredService<HomeDbContext>(), services.GetRequiredService<SettingsReader>(), services.GetRequiredService<IZones>());
        var people = await db.People.AsNoTracking().Where(p => p.Subject != null && db.NotificationsSent.Any(n => n.Held && n.PersonId == p.Id)).Select(p => new { p.Id, p.Subject, p.SignedInAsAdult }).ToListAsync(ct);
        if (people.Count == 0) return;
        var (notifier, modules, features) = (services.GetRequiredService<Notifier>(), services.GetRequiredService<ModuleSet>(), services.GetRequiredService<IFeatures>());
        // As they stand now: moved or turned off a moment ago, on whichever container.
        await services.GetRequiredService<HouseholdSettings>().TakeUpAsync(ct);
        var parts = await services.GetRequiredService<PartsStore>().AllAsync(ct);
        var kinds = modules.Known.SelectMany(m => (m.Notifications ?? []).Select(k => (Part: m.Id, Kind: k))).ToDictionary(k => Notifier.Key(k.Part, k.Kind));
        var oldest = now.AddDays(-settings.Get(HomeSettings.ClearedFor));
        foreach (var person in people)
        {
            if (QuietHours.IsNow(settings, person.Id, now, await zones.OfAsync(person.Subject!, ct))) continue;
            // The mark is taken off first, as every notification is claimed before it's sent. So it's said once, and what's held after this is counted apart.
            var all = await db.Database.SqlQuery<Held>($"""UPDATE home.notifications_sent SET held = false WHERE person_id = {person.Id} AND held RETURNING kind AS "Kind", item AS "Item" """).ToListAsync(ct);
            // Opened, withdrawn, replaced or cleared, there's nothing left of it to see.
            var there = (await db.Notices.AsNoTracking().Where(n => n.PersonId == person.Id && n.Until > now && !db.ClearedAttention.Any(c => c.PersonId == n.PersonId && c.Part == n.Part && c.Item == n.Item && c.At >= oldest))
                .Select(n => n.Item).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var letIn = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id).ToDictionaryAsync(a => a.What, a => a.Allowed, ct);
            var held = all.Where(h => (h.Item is null || there.Contains(h.Item)) && kinds.TryGetValue(h.Kind, out var of)
                && parts.GetValueOrDefault(of.Part) is { On: true } part && Notifier.MayOpen(part, person.SignedInAsAdult, letIn.TryGetValue(part.Id, out var allowed) ? allowed : null)
                && (of.Kind.Feature is not { } needs || features.On(needs)) && settings.Get(NotificationSettings.IsOn(h.Kind, of.Kind), person.Id))
                .ToList();
            // One said twice is on the list once.
            held = [.. held.Where(h => h.Item is not null).DistinctBy(h => h.Item), .. held.Where(h => h.Item is null)];
            if (held.Count == 0) continue;
            bool AdultsOnly(Held h) => parts[kinds[h.Kind].Part] is { } part && (part.NoChildren || part.AdultsOnly && !letIn.ContainsKey(part.Id));
            // A kind that's named says what its part does, so it goes to no phone that part's kept from.
            await notifier.SendAsync(person.Id, ModuleSet.Home, QuietHours.Over, Says(held, k => (kinds[k].Part, kinds[k].Kind.Title)), null, held.All(AdultsOnly) || held.Any(h => h.Item is null && AdultsOnly(h)), ct);
        }
    }

    /// <summary>What's on the list is counted. What isn't can't be found there, so it's named by its kind.</summary>
    internal static Notice Says(IReadOnlyList<Held> held, Func<string, (string Part, string Title)> of)
    {
        var listed = held.Count(h => h.Item is not null);
        var others = held.Where(h => h.Item is null).GroupBy(h => h.Kind).Select(k => (of(k.Key).Part, Says: k.Count() == 1 ? of(k.Key).Title : $"{of(k.Key).Title} ({k.Count()})")).ToList();
        string[] says =
        [
            .. listed switch { 0 => [], 1 => ["There's 1 thing to see."], _ => (string[])[$"There are {listed} things to see."] },
            .. others.Count == 0 ? [] : (string[])[(listed == 0 ? "" : "Also: ") + string.Join(", ", others.Select(o => o.Says)) + "."],
        ];
        return new("While it was quiet", string.Join(' ', says), listed > 0 ? "/attention" : others.Select(o => o.Part).Distinct().ToList() is [var one] ? "/" + one : "/", "quiet-over");
    }
}
