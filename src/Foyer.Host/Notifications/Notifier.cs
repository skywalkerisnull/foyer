using System.Diagnostics.Metrics;
using System.Linq.Expressions;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>
/// Tells people things, from whichever container has something to say: on their list (<see cref="Notices"/>), and on their devices. One that's due is first claimed in
/// <c>home.notifications_sent</c>, and only the claim that gets in goes on, so a restart or a second container never repeats it.
/// </summary>
internal sealed class Notifier(HomeDbContext db, PartsStore parts, IFeatures features, SettingsReader settings, HouseholdSettings house, IPushTransport transport, Notices notices, IZones zones, TimeProvider clock, IConfiguration configuration, ILogger<Notifier> log) : INotifier
{
    /// <summary>How long what was sent is remembered.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    private static readonly TimeSpan Usual = TimeSpan.FromHours(1);
    private static readonly Counter<long> Pushes = Telemetry.Meter.CreateCounter<long>("foyer.notifications", null, "Notifications handed to a push service, by part, kind and what became of them.");

    /// <summary>How a kind is kept: "mise.start_by".</summary>
    public static string Key(string module, NotificationKind kind) => $"{module}.{kind.Id}";

    /// <summary>Whether a part is open to someone, by what's known without their being here: their latest sign-in, and what an adult has said of them. Never to someone with none: they
    /// haven't signed in, or came the last time with no role here.</summary>
    internal static bool MayOpen(PartStatus part, bool? adult, bool? letIn) =>
        PartRules.MayOpen(part, member: adult is not null, adult ?? false, letIn is { } said ? new Dictionary<string, bool> { [part.Id] = said } : null);

    public async Task<IReadOnlyList<Listener>> ListenersAsync(string module, NotificationKind kind, CancellationToken ct)
    {
        if (kind.Feature is { } needs && !features.On(needs) || (await parts.AllAsync(ct)).GetValueOrDefault(module) is not { On: true } part) return [];
        await house.TakeUpAsync(ct);
        var key = Key(module, kind);
        var people = await (from p in db.People.AsNoTracking()
                            let letIn = db.PersonAccess.Where(a => a.PersonId == p.Id && a.What == module).Select(a => (bool?)a.Allowed).FirstOrDefault()
                            where p.Subject != null && letIn != false && (letIn == true || !part.LetInOnly)
                            select new { p.Id, p.Subject, p.SignedInAsAdult, LetIn = letIn, Phone = db.PushDevices.Any(d => d.PersonId == p.Id && d.Enabled && (d.IsAdult || !part.NoChildren && (!part.AdultsOnly || letIn == true))) }).ToListAsync(ct);
        // Whoever has it on and a phone; and for what's listed, whoever can open the part.
        return [.. people.Where(p => p.Phone && settings.Get(NotificationSettings.IsOn(key, kind), p.Id) || kind.Listed > TimeSpan.Zero && MayOpen(part, p.SignedInAsAdult, p.LetIn)).Select(p => new Listener(p.Subject!, LeadOf(key, kind, p.Id), p.Id))];
    }

    public async Task<bool> SendOnceAsync(string module, NotificationKind kind, string subject, string about, DateTimeOffset due, Notice notice, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Max(notice.About?.Length ?? 0, notice.Occasion?.Length ?? 0), Notice.LongestAbout, nameof(notice));
        // The same as AttentionKey asks: otherwise it would go by its words, and could be neither withdrawn nor heard of.
        if (notice.About is { } id && string.IsNullOrWhiteSpace(id) || (notice.About + notice.Occasion).Any(char.IsControl)) throw new ArgumentException("What a notice is about, and its occasion, are ids: not empty, and with no control characters.", nameof(notice));
        if (kind.Feature is { } needs && !features.On(needs) || (await parts.AllAsync(ct)).GetValueOrDefault(module) is not { On: true } part) return false;
        var choice = Key(module, kind);
        if (await db.People.AsNoTracking().Where(p => p.Subject == subject).Select(p => new
            {
                p.Id, p.SignedInAsAdult,
                LetIn = db.PersonAccess.Where(a => a.PersonId == p.Id && a.What == module).Select(a => (bool?)a.Allowed).FirstOrDefault(),
            }).FirstOrDefaultAsync(ct) is not { } person) return false;
        if (person.LetIn == false || part.LetInOnly && person.LetIn is null) return false;
        // To the second: the same moment worked out again is the same row.
        var at = new DateTimeOffset(due.UtcTicks - due.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var (now, listed) = (clock.GetUtcNow(), kind.Listed > TimeSpan.Zero && MayOpen(part, person.SignedInAsAdult, person.LetIn));
        var key = listed ? Notices.KeyOf(module, notice, at) : null;
        // "Off" holds from the moment it was said, whichever container was told: what's sent can't be had back. Before it's claimed, or one that failed here would never be sent.
        await house.TakeUpAsync(ct);
        // "Off" is off the phone. In quiet hours it's marked as held, and AfterQuiet says that there was something.
        var push = settings.Get(NotificationSettings.IsOn(choice, kind), person.Id);
        var held = push && !kind.AnyHour && await IsQuietAsync(person.Id, ct);
        // Claimed and kept as one: a container that stops here has done both or neither.
        var claimed = key is null
            ? await db.Database.ExecuteSqlAsync($"INSERT INTO home.notifications_sent (person_id, kind, about, due_at, sent_at, held) VALUES ({person.Id}, {choice}, {Short(about)}, {at}, {now}, {held}) ON CONFLICT DO NOTHING", ct)
            : await db.Database.ExecuteSqlAsync($"""
                WITH replaced AS (UPDATE home.notifications_sent s SET held = false FROM home.notices n
                        WHERE n.person_id = {person.Id} AND n.part = {module} AND n.tag = {Short(notice.Tag)} AND s.person_id = n.person_id AND s.item = n.item AND s.held),
                    claimed AS (INSERT INTO home.notifications_sent (person_id, kind, about, due_at, sent_at, held, item) VALUES ({person.Id}, {choice}, {Short(about)}, {at}, {now}, {held}, {key.Item}) ON CONFLICT DO NOTHING RETURNING person_id)
                INSERT INTO home.notices (id, person_id, part, kind, tag, item, about, occasion, words, at, until)
                SELECT {Guid.CreateVersion7()}, person_id, {module}, {kind.Id}, {Short(notice.Tag)}, {key.Item}, {notice.About}::text, {notice.Occasion}::text, {notices.Close(notice)}, {now}, {now + kind.Listed} FROM claimed
                ON CONFLICT (person_id, part, tag) DO UPDATE SET id = EXCLUDED.id, kind = EXCLUDED.kind, item = EXCLUDED.item, about = EXCLUDED.about, occasion = EXCLUDED.occasion, words = EXCLUDED.words, at = EXCLUDED.at, until = EXCLUDED.until
                """, ct);
        if (claimed == 0) return false;
        if (push && !held) await SendAsync(person.Id, module, kind, notice, key, part.NoChildren || part.AdultsOnly && person.LetIn is null, ct);
        return true;

        static string Short(string id) => id.Length > Notice.LongestAbout ? id[..Notice.LongestAbout] : id;
    }

    /// <summary>Whether it's quiet hours for them, by their own clock.</summary>
    private async Task<bool> IsQuietAsync(Guid person, CancellationToken ct) => settings.Get(QuietHours.On, person)
        && await db.People.AsNoTracking().Where(p => p.Id == person).Select(p => p.Subject).FirstOrDefaultAsync(ct) is { } subject
        && QuietHours.IsNow(settings, person, clock.GetUtcNow(), await zones.OfAsync(subject, ct));

    /// <summary>What's withdrawn: exactly that, never what only starts the same. One child's dose isn't another's.</summary>
    internal static Expression<Func<NoticeEntity, bool>> Told(string module, string about, string? occasion) =>
        n => n.Part == module && n.About == about && (occasion == null || n.Occasion == occasion);

    public async Task WithdrawAsync(string module, string about, string? occasion = null, CancellationToken ct = default)
    {
        try
        {
            var told = db.Notices.Where(Told(module, about, occasion));
            await db.NotificationsSent.Where(s => s.Held && told.Any(n => n.PersonId == s.PersonId && n.Item == s.Item)).ExecuteUpdateAsync(s => s.SetProperty(x => x.Held, false), ct);
            await told.ExecuteDeleteAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // What it's about is saved already: failing here would have it done again. The notice goes when its time is up.
            log.LogWarning(e, "Couldn't withdraw a notice of {Part}'s", module);
        }
    }

    /// <summary>Sends to each of a person's devices that's turned on. One its push service says is gone is removed. <c>Push:Enabled=false</c> stops this and nothing else: the list goes on.</summary>
    /// <param name="key">Which it is on their list; null when it isn't there.</param>
    public async Task<(int Delivered, int Failed)> SendAsync(Guid person, string module, NotificationKind kind, Notice notice, AttentionKey? key, bool adultsOnly, CancellationToken ct)
    {
        if (!configuration.GetValue("Push:Enabled", true)) return (0, 0);
        var devices = await db.PushDevices.Where(d => d.PersonId == person && d.Enabled && (d.IsAdult || !adultsOnly)).ToListAsync(ct);
        var (delivered, failed) = (0, 0);
        foreach (var device in devices)
        {
            PushOutcome outcome;
            try
            {
                outcome = await transport.SendAsync(device, notice, key?.ToString(), kind.GoodFor ?? Usual, kind.Urgent, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Push to {Service} failed", PushEndpoints.Service(device.Endpoint));
                outcome = PushOutcome.Failed;
            }

            Pushes.Add(1, new(Telemetry.PartTag, module), new("kind", kind.Id), new("outcome", outcome.ToString().ToLowerInvariant()));
            if (outcome == PushOutcome.Delivered)
            {
                delivered++;
                device.LastSentAt = clock.GetUtcNow();
                device.Failures = 0;
            }
            else
            {
                failed++;
                if (outcome == PushOutcome.Gone) db.PushDevices.Remove(device);
                else device.Failures++;
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear(); // taken away by its owner meanwhile
        }

        return (delivered, failed);
    }

    public NotificationLead? LeadOf(string key, NotificationKind kind, Guid person) =>
        kind.Lead is null ? null : new(settings.Get(NotificationSettings.DaysAhead(key, kind), person), settings.Get(NotificationSettings.At(key, kind), person));
}

/// <summary>Forgets, once an hour, what was sent long ago, and what Lumen was asked longer ago than the home keeps. The front's work.</summary>
internal sealed class SentNotificationsTidy(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SentNotificationsTidy> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync("home", "tidy notifications", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var before = clock.GetUtcNow() - Notifier.Kept;
                        await scope.ServiceProvider.GetRequiredService<HomeDbContext>().NotificationsSent.Where(n => n.SentAt < before).ExecuteDeleteAsync(stoppingToken);
                        // Put back a moment ago, nothing goes.
                        await scope.ServiceProvider.GetRequiredService<HouseholdSettings>().TakeUpAsync(stoppingToken);
                        await Lumen.LumenKeeping.TidyAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), scope.ServiceProvider.GetRequiredService<SettingsReader>(), clock.GetUtcNow(), stoppingToken);
                        await scope.ServiceProvider.GetRequiredService<Assistants.AssistantStore>().TidyAsync(stoppingToken);
                    });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogWarning(e, "Couldn't forget old notifications; trying again next hour");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
