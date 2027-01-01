using System.Security.Claims;
using System.Text.Json;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>
/// What people were told, kept for their list (<c>home.notices</c>, ADR-0018). The words can name a medicine or an amount: they're closed, and never in a log. Someone
/// who can no longer open the part isn't shown what it told them.
/// </summary>
internal sealed class Notices(HomeDbContext db, IDataProtectionProvider keys, ModuleSet modules, PartsStore parts, IFeatures features, HeardBackQueue queue, TimeProvider clock)
{
    private readonly KeptWords words = new(keys, "foyer.notices.v1");

    /// <summary>Which one this is, as <see cref="AttentionKey"/> has it for what's waiting. A notice whose part gives no occasion is told apart by when it was due: the same words next week are another.</summary>
    internal static AttentionKey KeyOf(string part, Notice notice, DateTimeOffset due) =>
        AttentionKey.Of(part, new(notice.Title, notice.Body, notice.Path, Occasion: notice.Occasion ?? (notice.About is null ? due.UtcDateTime.ToString("O") : null), About: notice.About));

    internal string Close(Notice notice) => words.Close(JsonSerializer.Serialize<string[]>([notice.Title, notice.Body, notice.Path]));

    /// <summary>Title, body and path; null when they can't be read.</summary>
    internal (string Title, string Body, string Path)? Open(string closed)
    {
        try
        {
            return words.Open(closed) is { } text && JsonSerializer.Deserialize<string[]>(text) is [{ } title, { } body, { } path] ? (title, body, path) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The person's own, newest first. One from a part they can't open now, or that can't be read, is dropped and nothing is said of it.</summary>
    public async Task<IReadOnlyList<Finding>> OfAsync(Guid person, ClaimsPrincipal user, IReadOnlyCollection<string> only, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var kept = await db.Notices.AsNoTracking().Where(n => n.PersonId == person && n.Until > now).OrderByDescending(n => n.At).ThenBy(n => n.Id).ToListAsync(ct);
        var (found, dropped) = (new List<Finding>(), new List<Guid>());
        foreach (var notice in kept.Where(n => only.Count == 0 || only.Contains(n.Part)))
        {
            if (!await MayAsync(notice, user, ct) || Open(notice.Words) is not var (title, body, path)) dropped.Add(notice.Id);
            else found.Add(new Finding { Part = notice.Part, Title = title, Detail = body, Path = path, Action = "Open", Key = AttentionKey.Kept(notice).ToString(), ToldAt = Timestamp.FromDateTimeOffset(notice.At) });
        }

        if (dropped.Count > 0)
        {
            // The bell and the page often ask together: one leaves to the other what it's already deleting.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var held = await db.Notices.Where(n => dropped.Contains(n.Id)).ForUpdateSkippingHeld().Select(n => n.Id).ToListAsync(ct);
            await db.Notices.Where(n => held.Contains(n.Id)).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }

        return found;
    }

    /// <summary>They've opened it, so it's done with. Where to go, or null when it isn't there any more.</summary>
    public async Task<string?> OpenAsync(Guid person, ClaimsPrincipal user, AttentionKey key, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var notice = await db.Notices.AsNoTracking().Where(n => n.PersonId == person && n.Part == key.Part && n.Item == key.Item).ForUpdate().FirstOrDefaultAsync(ct);
        if (notice is null || notice.Until <= clock.GetUtcNow() || !await MayAsync(notice, user, ct)) return null;
        var told = await queue.AddAsync(person, Did.Opened, [AttentionKey.Kept(notice)], ct);
        await db.NotificationsSent.Where(s => s.Held && s.PersonId == person && s.Item == notice.Item).ExecuteUpdateAsync(s => s.SetProperty(x => x.Held, false), ct);
        await db.Notices.Where(n => n.Id == notice.Id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        if (told) queue.Wake();
        return Open(notice.Words)?.Path;
    }

    // Foyer's own is anybody's in the home: a page that was sent to them. The page asks for itself as it's opened.
    private async Task<bool> MayAsync(NoticeEntity notice, ClaimsPrincipal user, CancellationToken ct) => notice.Part == ModuleSet.Home ? user.IsMember()
        : modules.Known.FirstOrDefault(m => m.Id == notice.Part) is { } part && modules.IsInstalled(part.Id) && await parts.StateAsync(part.Id, user, ct: ct) != PartState.Hidden
        && !(part.Notifications?.FirstOrDefault(k => k.Id == notice.Kind)?.Feature is { } needs && !features.On(needs));
}

/// <summary>Deletes, each minute, what's past its time. In every container, as every one keeps notices: words aren't to outlive their time because the front is down. One leaves to another what it's already deleting.</summary>
internal sealed class NoticesTidy(IServiceScopeFactory scopes, ISettings settings, TimeProvider clock, ILogger<NoticesTidy> log) : BackgroundService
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
                    await Telemetry.RoundAsync("home", "tidy notices", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
                        await TidyAsync(db, clock.GetUtcNow(), settings.Get(ServerSettings.HeardBack), stoppingToken);
                    });
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(e, "Couldn't delete old notices; trying again in a minute");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    internal static async Task TidyAsync(HomeDbContext db, DateTimeOffset now, TimeSpan tried, CancellationToken ct)
    {
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var over = await db.Notices.Where(n => n.Until <= now).ForUpdateSkippingHeld().Select(n => n.Id).ToListAsync(ct);
            if (over.Count > 0) await db.Notices.Where(n => over.Contains(n.Id)).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // For a part whose container has gone for good. One that's there drops its own.
        var before = now - tried - TimeSpan.FromHours(1);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var unheard = await db.HeardBack.Where(h => h.At < before).ForUpdateSkippingHeld().Select(h => h.Id).ToListAsync(ct);
            if (unheard.Count > 0) await db.HeardBack.Where(h => unheard.Contains(h.Id)).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }
    }
}
