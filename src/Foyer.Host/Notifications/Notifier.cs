using System.Diagnostics.Metrics;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>
/// Sends notifications to people's devices, from whichever container has something to say. One that's due is first claimed in
/// <c>home.notifications_sent</c>, and only the claim that gets in sends, so a restart or a second container never repeats it.
/// </summary>
internal sealed class Notifier(HomeDbContext db, PartsStore parts, IFeatures features, IPushTransport transport, TimeProvider clock, ILogger<Notifier> log) : INotifier
{
    /// <summary>How long what was sent is remembered.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    private static readonly TimeSpan Usual = TimeSpan.FromHours(1);
    private static readonly Counter<long> Pushes = Telemetry.Meter.CreateCounter<long>("foyer.notifications", null, "Notifications handed to a push service, by part, kind and what became of them.");

    /// <summary>How a kind is kept: "mise.start_by".</summary>
    public static string Key(string module, NotificationKind kind) => $"{module}.{kind.Id}";

    public async Task<IReadOnlyList<Listener>> ListenersAsync(string module, NotificationKind kind, CancellationToken ct)
    {
        if (kind.Feature is { } needs && !features.On(needs) || (await parts.AllAsync(ct)).GetValueOrDefault(module) is not { On: true } part) return [];
        var key = Key(module, kind);
        var people = await (from p in db.People.AsNoTracking()
                            let letIn = db.PersonAccess.Where(a => a.PersonId == p.Id && a.What == module).Select(a => (bool?)a.Allowed).FirstOrDefault()
                            where p.Subject != null && letIn != false && (letIn == true || !part.LetInOnly) && db.PushDevices.Any(d => d.PersonId == p.Id && d.Enabled && (d.IsAdult || !part.NoChildren && (!part.AdultsOnly || letIn == true)))
                            join c in db.NotificationChoices.Where(c => c.Kind == key) on p.Id equals c.PersonId into said
                            from c in said.DefaultIfEmpty()
                            select new { p.Subject, Choice = c }).ToListAsync(ct);
        return [.. people.Where(p => p.Choice?.Enabled ?? kind.DefaultOn).Select(p => new Listener(p.Subject!, LeadOf(kind, p.Choice)))];
    }

    public async Task<bool> SendOnceAsync(string module, NotificationKind kind, string subject, string about, DateTimeOffset due, Notice notice, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(about);
        if (kind.Feature is { } needs && !features.On(needs) || (await parts.AllAsync(ct)).GetValueOrDefault(module) is not { On: true } part) return false;
        if (await db.People.AsNoTracking().Where(p => p.Subject == subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) is not { } person) return false;
        var letIn = await db.PersonAccess.Where(a => a.PersonId == person && a.What == module).Select(a => (bool?)a.Allowed).FirstOrDefaultAsync(ct);
        if (letIn == false || part.LetInOnly && letIn is null) return false;
        // To the second: the same moment worked out again is the same row.
        var at = new DateTimeOffset(due.UtcTicks - due.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var key = about.Length > 120 ? about[..120] : about;
        var claimed = await db.Database.ExecuteSqlAsync(
            $"INSERT INTO home.notifications_sent (person_id, kind, about, due_at, sent_at) VALUES ({person}, {Key(module, kind)}, {key}, {at}, {clock.GetUtcNow()}) ON CONFLICT DO NOTHING", ct);
        if (claimed == 0) return false;
        await SendAsync(person, module, kind, notice, part.NoChildren || part.AdultsOnly && letIn is null, ct);
        return true;
    }

    /// <summary>Sends to each of a person's devices that's turned on. One its push service says is gone is removed.</summary>
    public async Task<(int Delivered, int Failed)> SendAsync(Guid person, string module, NotificationKind kind, Notice notice, bool adultsOnly, CancellationToken ct)
    {
        var devices = await db.PushDevices.Where(d => d.PersonId == person && d.Enabled && (d.IsAdult || !adultsOnly)).ToListAsync(ct);
        var (delivered, failed) = (0, 0);
        foreach (var device in devices)
        {
            PushOutcome outcome;
            try
            {
                outcome = await transport.SendAsync(device, notice, kind.GoodFor ?? Usual, kind.Urgent, ct);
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

    public static NotificationLead? LeadOf(NotificationKind kind, NotificationChoiceEntity? choice) =>
        kind.Lead is { } usual ? new(choice?.LeadDays ?? usual.DaysBefore, choice?.LeadTime ?? usual.Time) : null;
}

/// <summary>Forgets, once an hour, what was sent long ago. The front's work.</summary>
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
