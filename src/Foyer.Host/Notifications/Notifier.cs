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
/// What's to go to a phone says so in its claim until it has (<see cref="NotificationSentEntity.PushSince"/>): a container that stops in between loses nothing, as the part works the same out again and
/// whoever finds it owed sends it. One that stops in the moment between a push service taking it and that being written down has it sent twice, and on the phone the second takes the first's place.
/// </summary>
internal sealed class Notifier(HomeDbContext db, PartsStore parts, IFeatures features, SettingsReader settings, HouseholdSettings house, Due.DueTimes due, IPushTransport transport, Notices notices, ModuleSet modules, IZones zones, TimeProvider clock, IConfiguration configuration, ILogger<Notifier> log) : INotifier
{
    private static readonly Counter<long> Pushes = Telemetry.Meter.CreateCounter<long>("foyer.notifications", null, "Notifications handed to a push service, by part, kind and what became of them.");

    /// <summary>What Foyer itself tells people, beside an assistant's asking, which has ways of its own.</summary>
    public static IReadOnlyList<NotificationKind> OfHome { get; } = [PagesSent.Kind, Lumen.UnfinishedAnswers.Kind];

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
        if (kind.Feature is { } needs && !features.On(needs) || (await parts.AllNowAsync(ct)).GetValueOrDefault(module) is not { On: true } part) return false;
        if (await db.People.AsNoTracking().Where(p => p.Subject == subject).Select(p => new
            {
                p.Id, p.SignedInAsAdult,
                LetIn = db.PersonAccess.Where(a => a.PersonId == p.Id && a.What == module).Select(a => (bool?)a.Allowed).FirstOrDefault(),
            }).FirstOrDefaultAsync(ct) is not { } person) return false;
        if (person.LetIn == false || part.LetInOnly && person.LetIn is null) return false;
        return await OnceAsync(person.Id, module, kind, about, due, notice, kind.Listed > TimeSpan.Zero && MayOpen(part, person.SignedInAsAdult, person.LetIn), part.NoChildren || part.AdultsOnly && person.LetIn is null, ct);
    }

    /// <summary>The same for what Foyer itself has to say to one person (<see cref="OfHome"/>): it's always there, and open to all of them.</summary>
    public Task<bool> SendOnceAsync(Guid person, NotificationKind kind, string about, DateTimeOffset due, Notice notice, CancellationToken ct) =>
        OnceAsync(person, ModuleSet.Home, kind, about, due, notice, kind.Listed > TimeSpan.Zero, adultsOnly: false, ct);

    private async Task<bool> OnceAsync(Guid person, string module, NotificationKind kind, string about, DateTimeOffset due, Notice notice, bool listed, bool adultsOnly, CancellationToken ct)
    {
        var choice = Key(module, kind);
        // To the second: the same moment worked out again is the same row.
        var at = new DateTimeOffset(due.UtcTicks - due.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var now = clock.GetUtcNow();
        var key = listed ? Notices.KeyOf(module, notice, at) : null;
        // "Off" holds from the moment it was said, whichever container was told: what's sent can't be had back. Before it's claimed, or one that failed here would never be sent.
        await house.TakeUpAsync(ct);
        // "Off" is off the phone. In quiet hours it's marked as held, and AfterQuiet says that there was something.
        var push = settings.Get(NotificationSettings.IsOn(choice, kind), person);
        var held = push && !kind.AnyHour && await IsQuietAsync(person, ct);
        var claim = new NotificationSentEntity { PersonId = person, Kind = choice, About = Short(about), DueAt = at, SentAt = now, Held = held, PushSince = push && !held ? now : null, Item = key?.Item };
        if (!(key is null ? await ClaimAsync(claim, ct) : await ClaimListedAsync(claim, key, module, kind, notice, ct)) && !await TakeOverAsync(claim, ct)) return false;
        if (claim.PushSince is null) return true;
        var its = Row(claim);
        await SendAsync(person, module, kind, notice, key, adultsOnly, ct, still: () => its.Where(n => n.PushSince != null).ExecuteUpdateAsync(s => s.SetProperty(n => n.PushSince, clock.GetUtcNow()), ct));
        // It's gone, so that's written down even as the container stops.
        await its.SettleAsync(CancellationToken.None);
        return true;
    }

    private async Task<bool> ClaimAsync(NotificationSentEntity claim, CancellationToken ct)
    {
        if (await db.InsertMissingAsync(claim, ct) == 0) return false;
        if (claim.Held) await HeldAsync(claim, ct);
        return true;
    }

    /// <summary>To be told of when it's no longer quiet.</summary>
    private async Task HeldAsync(NotificationSentEntity claim, CancellationToken ct)
    {
        await due.NoLaterThanAsync(db, ModuleSet.Home, AfterQuiet.Job, claim.SentAt, ct);
        due.Ring();
    }

    private IQueryable<NotificationSentEntity> Row(NotificationSentEntity claim) => db.NotificationsSent.Where(n => n.PersonId == claim.PersonId && n.Kind == claim.Kind && n.About == claim.About && n.DueAt == claim.DueAt);

    /// <summary>How long a push to one phone can take before whoever was sending it has stopped.</summary>
    internal static TimeSpan SendingTakes(SettingsReader settings) => settings.Get(ServerSettings.PushWait) + TimeSpan.FromSeconds(5);

    /// <summary>
    /// For one that was claimed before: whether it's still owed to their phone, and this is who sends it now. While another may be sending it this waits to see, as a part may write down that somebody's been told
    /// once it hears that they were. It goes by what they've chosen since: turned off, or quiet hours begun, it's left as that leaves one that's new.
    /// </summary>
    private async Task<bool> TakeOverAsync(NotificationSentEntity claim, CancellationToken ct)
    {
        while (await Row(claim).Where(n => !n.Held).Select(n => n.PushSince).FirstOrDefaultAsync(ct) is { } since)
        {
            var now = clock.GetUtcNow();
            if (since + SendingTakes(settings) > now)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), clock, ct);
                continue;
            }

            if (claim.PushSince is not null) claim.PushSince = now;
            if (await Row(claim).Where(n => !n.Held && n.PushSince == since).ExecuteUpdateAsync(s => s.SetProperty(n => n.Held, claim.Held).SetProperty(n => n.PushSince, claim.PushSince), ct) != 1) continue;
            if (claim.Held) await HeldAsync(claim, ct);
            return true;
        }

        return false;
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

        // What was replaced is no longer among what they're told of after quiet hours, or owed to their phone. The one just claimed can be about the same thing, and keeps its own mark.
        if (got && was is not null)
        {
            await db.NotificationsSent.Where(s => s.PersonId == claim.PersonId && s.Item == was && !(s.Kind == claim.Kind && s.About == claim.About && s.DueAt == claim.DueAt)).SettleAsync(ct);
        }

        // To be taken off again at its time, and told of when it's no longer quiet.
        if (got) await due.NoLaterThanAsync(db, ModuleSet.Home, NoticesTidy.Job, claim.SentAt + kind.Listed, ct);
        if (got && claim.Held) await due.NoLaterThanAsync(db, ModuleSet.Home, AfterQuiet.Job, claim.SentAt, ct);
        await transaction.CommitAsync(ct);
        if (got) due.Ring();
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
        // Each press is one of its own. Nobody works it out again, so it isn't marked as owed: whoever pressed is waiting, and sees that it didn't go.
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
            await WithdrawAsync(db.Notices.Where(Told(module, about, occasion)), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // What it's about is saved already: failing here would have it done again. The notice goes when its time is up.
            log.LogWarning(e, "Couldn't withdraw a notice of {Part}'s", module);
        }
    }

    public async Task TakenBackAsync(string module, IReadOnlyCollection<Guid>? just, CancellationToken ct)
    {
        try
        {
            var home = CurrentHome.Id;
            foreach (var row in await db.TakenBack.AsNoTracking().Where(t => t.HouseholdId == home && t.Part == module && (just == null || just.Contains(t.Id))).OrderBy(t => t.At).ToListAsync(ct))
            {
                var told = db.Notices.Where(Told(module, row.About, row.Occasion));
                await WithdrawAsync(just is null ? told.Where(n => n.At <= row.At) : told, ct);
                await db.TakenBack.Where(t => t.Id == row.Id).ExecuteDeleteAsync(ct);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // As above, though these are still there, and are looked at again.
            log.LogWarning(e, "Couldn't withdraw what {Part} took back", module);
        }
    }

    private async Task WithdrawAsync(IQueryable<NoticeEntity> told, CancellationToken ct)
    {
        await db.NotificationsSent.Where(s => told.Any(n => n.PersonId == s.PersonId && n.Item == s.Item)).SettleAsync(ct);
        await told.ExecuteDeleteAsync(ct);
    }

    /// <summary>Sends to each of a person's devices that's turned on. One its push service says is gone is removed. <c>Push:Enabled=false</c> stops this and nothing else: the list goes on.</summary>
    /// <param name="key">Which it is on their list; null when it isn't there.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="only">These of their devices and no others.</param>
    /// <param name="still">Said before each device after the first, so one with many isn't taken for having stopped.</param>
    public async Task<(int Delivered, int Failed)> SendAsync(Guid person, string module, NotificationKind kind, Notice notice, AttentionKey? key, bool adultsOnly, CancellationToken ct, IReadOnlyList<Guid>? only = null, Func<Task>? still = null)
    {
        if (!configuration.GetValue("Push:Enabled", true)) return (0, 0);
        var devices = await db.PushDevices.Where(d => d.PersonId == person && d.Enabled && (d.IsAdult || !adultsOnly) && (only == null || only.Contains(d.Id))).ToListAsync(ct);
        var from = modules.Known.FirstOrDefault(m => m.Id == module);
        var (delivered, failed) = (0, 0);
        foreach (var device in devices)
        {
            if (still is not null && delivered + failed > 0) await still();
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

            Pushes.Add(1, new(Telemetry.PartTag, module), new("kind", kind.Id), new("outcome", outcome.ToString().ToLowerInvariant()), Telemetry.Home);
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
            // They've gone, whether or not the container is stopping.
            await db.SaveChangesAsync(CancellationToken.None);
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

internal static class Settling
{
    /// <summary>There's nothing more to say of these: not after quiet hours, and not to a phone.</summary>
    public static Task<int> SettleAsync(this IQueryable<NotificationSentEntity> which, CancellationToken ct) =>
        which.Where(n => n.Held || n.PushSince != null).ExecuteUpdateAsync(s => s.SetProperty(n => n.Held, false).SetProperty(n => n.PushSince, (DateTimeOffset?)null), ct);
}

/// <summary>Forgets, once a night, what was sent long ago, and what Lumen was asked longer ago than the home keeps. The front's work.</summary>
internal sealed class SentNotificationsTidy(IServiceScopeFactory scopes, ISettings settings, TimeProvider clock, IZones zones) : IDueWork
{
    public string Part => ModuleSet.Home;
    public string Name => "old-rows";
    public bool IsTidy => true;

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        await RoundAsync(ct);
        moments.LookAgainTonight(zones.Home);
    }

    internal async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var before = clock.GetUtcNow().AddDays(-settings.Get(ServerSettings.SentKept));
        await scope.ServiceProvider.GetRequiredService<HomeDbContext>().NotificationsSent.Where(n => n.SentAt < before).ExecuteDeleteAsync(ct);
        // Put back a moment ago, nothing goes.
        await scope.ServiceProvider.GetRequiredService<HouseholdSettings>().TakeUpAsync(ct);
        await Lumen.LumenKeeping.TidyAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), scope.ServiceProvider.GetRequiredService<SettingsReader>(), clock.GetUtcNow(), ct);
        await scope.ServiceProvider.GetRequiredService<Assistants.AssistantStore>().TidyAsync(ct);
    }
}
