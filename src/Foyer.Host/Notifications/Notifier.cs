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
internal sealed class Notifier(HomeDbContext db, PartsStore parts, ClosingHome.ClosedHomes closed, IFeatures features, SettingsReader settings, HouseholdSettings house, IPushTransport transport, Notices notices, ModuleSet modules, IZones zones, TimeProvider clock, IConfiguration configuration, ILogger<Notifier> log) : INotifier
{
    private static readonly Counter<long> Pushes = Telemetry.Meter.CreateCounter<long>("foyer.notifications", null, "Notifications handed to a push service, by part, kind and what became of them.");

    /// <summary>How a kind is kept: "mise.start_by".</summary>
    public static string Key(string module, NotificationKind kind) => $"{module}.{kind.Id}";

    /// <summary>Whether a part is open to someone, by what's known without their being here: their latest sign-in, and what an adult has said of them. Never to someone with none: they
    /// haven't signed in, or came the last time with no role here.</summary>
    internal static bool MayOpen(PartStatus part, bool? adult, bool? letIn) =>
        PartRules.MayOpen(part, member: adult is not null, adult ?? false, letIn is { } said ? new Dictionary<string, bool> { [part.Id] = said } : null);

    public async Task<IReadOnlyList<Listener>> ListenersAsync(string module, NotificationKind kind, CancellationToken ct)
    {
        // Nobody is told anything of a home that's closed, and what was due meanwhile isn't told late.
        if (await closed.OfAsync(CurrentHome.Id, ct) is not null) return [];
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
        if (await closed.OfAsync(CurrentHome.Id, ct) is not null) return false;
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
        var claim = new NotificationSentEntity { PersonId = person.Id, Kind = choice, About = Short(about), DueAt = at, SentAt = now, Held = held, Item = key?.Item };
        if (!(key is null ? await db.InsertMissingAsync(claim, ct) == 1 : await ClaimListedAsync(claim, key, module, kind, notice, ct))) return false;
        if (push && !held) await SendAsync(person.Id, module, kind, notice, key, part.NoChildren || part.AdultsOnly && person.LetIn is null, ct);
        return true;
    }

    /// <summary>Claimed and kept as one: a container that stops here has done both or neither.</summary>
    private async Task<bool> ClaimListedAsync(NotificationSentEntity claim, AttentionKey key, string module, NotificationKind kind, Notice notice, CancellationToken ct)
    {
        var tag = Short(notice.Tag);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Which it takes the place of on their list, looked at before this one is on it.
        var was = await db.Notices.Where(n => n.PersonId == claim.PersonId && n.Part == module && n.Tag == tag).Select(n => n.Item).FirstOrDefaultAsync(ct);
        var got = await db.InsertMissingAsync(claim, ct) == 1;
        if (got)
        {
            await db.UpsertAsync(new NoticeEntity
            {
                Id = Guid.CreateVersion7(), PersonId = claim.PersonId, Part = module, Kind = kind.Id, Tag = tag, Item = key.Item, About = notice.About, Occasion = notice.Occasion, Words = notices.Close(notice), At = claim.SentAt, Until = claim.SentAt + kind.Listed,
            }, ct, on: n => new { n.PersonId, n.Part, n.Tag }, change: n => new { n.Id, n.Kind, n.Item, n.About, n.Occasion, n.Words, n.At, n.Until });
        }

        // What was replaced is no longer among what they're told of after quiet hours. The one just claimed can be about the same thing, and keeps its own mark.
        if (got && was is not null)
        {
            await db.NotificationsSent.Where(s => s.Held && s.PersonId == claim.PersonId && s.Item == was && !(s.Kind == claim.Kind && s.About == claim.About && s.DueAt == claim.DueAt))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Held, false), ct);
        }

        await transaction.CommitAsync(ct);
        return got;
    }

    /// <summary>
    /// A page somebody sent (<see cref="PagesSent"/>). To oneself it's pressed, so it's sent whatever's off or quiet. To another it's theirs to have off, and their quiet hours hold it. Whether they may
    /// open the part has been asked.
    /// </summary>
    /// <param name="part">The one the page is in, or Foyer itself.</param>
    /// <param name="own">Which of their devices, when it's to oneself; null when it's to another.</param>
    public async Task<(int Delivered, int Failed)> SendPageAsync(Guid person, string part, Notice notice, IReadOnlyList<Guid>? own, CancellationToken ct)
    {
        var (now, kind, choice) = (clock.GetUtcNow(), PagesSent.Kind, Key(ModuleSet.Home, PagesSent.Kind));
        var status = part == ModuleSet.Home ? null : (await parts.AllAsync(ct)).GetValueOrDefault(part);
        var letIn = status is not null && await db.PersonAccess.AnyAsync(a => a.PersonId == person && a.What == part && a.Allowed, ct);
        await house.TakeUpAsync(ct);
        var push = own is not null || settings.Get(NotificationSettings.IsOn(choice, kind), person);
        var held = push && own is null && await IsQuietAsync(person, ct);
        var key = Notices.KeyOf(part, notice, now);
        // Each press is one of its own.
        await ClaimListedAsync(new() { PersonId = person, Kind = choice, About = Guid.CreateVersion7().ToString("N"), DueAt = now, SentAt = now, Held = held, Item = key.Item }, key, part, kind, notice, ct);
        return push && !held ? await SendAsync(person, part, kind, notice, key, status is { NoChildren: true } || status is { AdultsOnly: true } && !letIn, ct, own) : (0, 0);
    }

    private static string Short(string id) => id.Length > Notice.LongestAbout ? id[..Notice.LongestAbout] : id;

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
    /// <param name="only">These of their devices and no others.</param>
    public async Task<(int Delivered, int Failed)> SendAsync(Guid person, string module, NotificationKind kind, Notice notice, AttentionKey? key, bool adultsOnly, CancellationToken ct, IReadOnlyList<Guid>? only = null)
    {
        if (!configuration.GetValue("Push:Enabled", true)) return (0, 0);
        var devices = await db.PushDevices.Where(d => d.PersonId == person && d.Enabled && (d.IsAdult || !adultsOnly) && (only == null || only.Contains(d.Id))).ToListAsync(ct);
        var from = modules.Known.FirstOrDefault(m => m.Id == module);
        var (delivered, failed) = (0, 0);
        foreach (var device in devices)
        {
            PushOutcome outcome;
            try
            {
                outcome = await transport.SendAsync(device, notice, from, key?.ToString(), kind.GoodFor ?? settings.Get(ServerSettings.PushLife), kind.Urgent, ct);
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
internal sealed class SentNotificationsTidy(IServiceScopeFactory scopes, ISettings settings, TimeProvider clock, ILogger<SentNotificationsTidy> log) : BackgroundService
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
                    await RoundAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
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

    internal Task RoundAsync(CancellationToken ct) => Telemetry.RoundAsync("home", "tidy notifications", async () =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var before = clock.GetUtcNow().AddDays(-settings.Get(ServerSettings.SentKept));
        await scope.ServiceProvider.GetRequiredService<HomeDbContext>().NotificationsSent.Where(n => n.SentAt < before).ExecuteDeleteAsync(ct);
        // Put back a moment ago, nothing goes.
        await scope.ServiceProvider.GetRequiredService<HouseholdSettings>().TakeUpAsync(ct);
        await Lumen.LumenKeeping.TidyAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), scope.ServiceProvider.GetRequiredService<SettingsReader>(), clock.GetUtcNow(), ct);
        await scope.ServiceProvider.GetRequiredService<Assistants.AssistantStore>().TidyAsync(ct);
    });
}
