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

    /// <summary>When to look whether they're over: as they end by that clock, and within the hour whatever it does that night.</summary>
    public static DateTimeOffset EndsAfter(SettingsReader settings, Guid person, DateTimeOffset now, TimeZoneInfo zone)
    {
        var here = TimeZoneInfo.ConvertTime(now, zone);
        var left = (settings.Get(Until, person) - TimeOnly.FromDateTime(here.DateTime)) is var wait && wait > TimeSpan.Zero ? wait : TimeSpan.FromDays(1);
        return now + (left < TimeSpan.FromHours(1) ? left : TimeSpan.FromHours(1));
    }
}

/// <summary>
/// Says once to each person how much was held back, once it isn't quiet for them any more: they ended, were turned off part-way or were moved. The front's work.
/// </summary>
internal sealed class AfterQuiet(IServiceProvider services) : IDueWork
{
    public const string Job = "after-quiet";
    public string Part => ModuleSet.Home;
    public string Name => Job;
    public Task RunAsync(Moments moments, CancellationToken ct) => RunAsync(services, moments, ct);

    /// <param name="Item">Null when it was only ever for their phone.</param>
    /// <param name="Part">Whose it is: its kind's, or for a page somebody sent, the one the page is in.</param>
    internal sealed record Held(string Kind, string? Item, string Part = "");

    internal static Task RunAsync(IServiceProvider services, DateTimeOffset now, CancellationToken ct) => RunAsync(services, new Moments(now), ct);

    internal static async Task RunAsync(IServiceProvider services, Moments moments, CancellationToken ct)
    {
        var now = moments.Now;
        var (db, settings, zones) = (services.GetRequiredService<HomeDbContext>(), services.GetRequiredService<SettingsReader>(), services.GetRequiredService<IZones>());
        var people = await db.People.AsNoTracking().Where(p => p.Subject != null && db.NotificationsSent.Any(n => n.Held && n.PersonId == p.Id)).Select(p => new { p.Id, p.Subject, p.SignedInAsAdult }).ToListAsync(ct);
        if (people.Count == 0) return;
        var (notifier, modules, features) = (services.GetRequiredService<Notifier>(), services.GetRequiredService<ModuleSet>(), services.GetRequiredService<IFeatures>());
        // As they stand now: moved or turned off a moment ago, on whichever container.
        await services.GetRequiredService<HouseholdSettings>().TakeUpAsync(ct);
        var parts = await services.GetRequiredService<PartsStore>().AllNowAsync(ct);
        var kinds = modules.Known.SelectMany(m => (m.Notifications ?? []).Select(k => (Part: m.Id, Kind: k))).Concat(Notifier.OfHome.Select(k => (Part: ModuleSet.Home, Kind: k))).ToDictionary(k => Notifier.Key(k.Part, k.Kind));
        foreach (var person in people)
        {
            if (await zones.OfAsync(person.Subject!, ct) is var zone && QuietHours.IsNow(settings, person.Id, now, zone))
            {
                moments.LookAgainAt(QuietHours.EndsAfter(settings, person.Id, now, zone));
                continue;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Marked as being said before it is, as every notification is, so one container says it. The marks go once it's said, and if this one stops first the next says it. What's held meanwhile has no such mark, and is counted apart.
            var marked = await db.NotificationsSent.Where(n => n.PersonId == person.Id && n.Held).OrderBy(n => n.DueAt).ThenBy(n => n.Kind).ThenBy(n => n.About).ForUpdate().ToListAsync(ct);
            if (marked.Count == 0) continue;
            if (marked.Max(n => n.PushSince) + Notifier.SendingTakes(settings) is { } another && another > now)
            {
                // Whoever's saying it may have stopped.
                moments.LookAgainAt(another);
                continue;
            }

            foreach (var n in marked) n.PushSince = now;
            await db.SaveChangesAsync(ct);
            var listed = await db.Notices.AsNoTracking().Where(n => n.PersonId == person.Id && n.Until > now).Select(n => new { n.Item, n.Part }).ToListAsync(ct);
            var letIn = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id).ToDictionaryAsync(a => a.What, a => a.Allowed, ct);
            // What they opened or cleared, and what was withdrawn or replaced, had its mark taken off then. So one that's no longer listed only ran out of time, and is named as one that never was.
            // A page somebody sent goes by the part it's in, which only the list still says.
            var held = marked.Select(n => new Held(n.Kind, n.Item, kinds.TryGetValue(n.Kind, out var its) ? its.Part != ModuleSet.Home ? its.Part : listed.FirstOrDefault(l => l.Item == n.Item)?.Part ?? "" : "")).Where(h => kinds.TryGetValue(h.Kind, out var of)
                    && (h.Part == ModuleSet.Home || parts.GetValueOrDefault(h.Part) is { On: true } part && Notifier.MayOpen(part, person.SignedInAsAdult, letIn.TryGetValue(part.Id, out var allowed) ? allowed : null))
                    && (of.Kind.Feature is not { } needs || features.On(needs)) && settings.Get(NotificationSettings.IsOn(h.Kind, of.Kind), person.Id))
                .Select(h => h.Item is { } item && listed.Any(l => l.Item == item) ? h : h with { Item = null }).ToList();
            await transaction.CommitAsync(ct);
            var said = db.NotificationsSent.Where(n => n.PersonId == person.Id && n.Held && n.PushSince != null);
            bool AdultsOnly(Held h) => parts.GetValueOrDefault(h.Part) is { } part && (part.NoChildren || part.AdultsOnly && !letIn.ContainsKey(part.Id));
            // A kind that's named says what its part does, so it goes to no phone that part's kept from.
            if (held.Count > 0)
            {
                await notifier.SendAsync(person.Id, ModuleSet.Home, QuietHours.Over, Says(held, k => (kinds[k].Part, kinds[k].Kind.Title)), null, held.All(AdultsOnly) || held.Any(h => h.Item is null && AdultsOnly(h)), ct, still: () => said.ExecuteUpdateAsync(s => s.SetProperty(n => n.PushSince, services.GetRequiredService<TimeProvider>().GetUtcNow()), ct));
            }

            await said.SettleAsync(CancellationToken.None);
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
