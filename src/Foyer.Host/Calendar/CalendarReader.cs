using System.Collections.Concurrent;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Calendar;

/// <summary>
/// Copies people's calendars from the services they've connected: six weeks back, which is all of this month as a grid, and three months ahead. The owner's choice is applied to what's asked for,
/// so what they don't share is neither read nor kept. One that can't be read keeps its last copy.
/// </summary>
internal sealed class CalendarReader(HomeDbContext db, ConnectionStore connections, IEnumerable<CalendarLink> links, ISettings settings, TimeProvider clock, ILogger<CalendarReader> log)
{
    public const int Back = 45, Ahead = 92;

    /// <summary>Whether all of a day is read, wherever the person looking is: the days at each end may only be in part.</summary>
    public static bool Covers(DateOnly day, DateOnly today) => day > today.AddDays(-Back) && day < today.AddDays(Ahead - 1);

    /// <summary>Reads all of someone's, or only one service's, or only one calendar. False when any of it couldn't be.</summary>
    public async Task<bool> ReadAsync(Guid person, CancellationToken ct, Guid? only = null, string? service = null)
    {
        var (any, whole) = (false, true);
        foreach (var link in links.Where(l => service is null || l.Service == service))
        {
            if (only is { } one && !await db.Calendars.ComingFrom(link.Service).AnyAsync(c => c.Id == one, ct)) continue;
            if (await connections.FindAsync(link.Service, person, ct) is not { } connection) continue;
            any = true;
            // One service's trouble isn't the other's.
            whole &= connection.State != ConnectionEntity.NeedsAgain && await ReadAsync(link, connection, person, ct, only);
        }

        return any && whole;
    }

    private async Task<bool> ReadAsync(CalendarLink link, ConnectionEntity connection, Guid person, CancellationToken ct, Guid? only)
    {
        var whole = true;
        try
        {
            if (only is null) await ListAsync(link, person, connection, ct);
            // The longest unread first, so one that always fails doesn't keep the rest waiting.
            foreach (var calendar in await db.Calendars.AsNoTracking().ComingFrom(link.Service).Where(c => c.PersonId == person && c.IsListed && c.Sharing != CalendarEntity.NotShared && (only == null || c.Id == only))
                .OrderBy(c => c.ReadAt != null).ThenBy(c => c.ReadAt).ThenBy(c => c.Id).ToListAsync(ct))
            {
                try
                {
                    await CopyAsync(link, calendar, connection, ct);
                }
                catch (Exception ex) when (ex is ConnectionException { OnlyThis: true } || (ex is not ConnectionException && !ct.IsCancellationRequested))
                {
                    log.LogWarning(ex, "One calendar couldn't be read; the others are.");
                    db.ChangeTracker.Clear();
                    whole = false;
                }
            }
        }
        catch (ConnectionException)
        {
            // Connections says what's wrong, and what to do. Asked to wait, too: the rest is for the next round.
            return false;
        }

        return whole;
    }

    /// <summary>The same for a page that's waiting: a few seconds at most, and the next round does what's left.</summary>
    public async Task<bool> ReadSoonAsync(Guid person, CancellationToken ct, Guid? only = null, string? service = null)
    {
        using var longest = new CancellationTokenSource(settings.Get(ServerSettings.CalendarWait), clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, longest.Token);
        try
        {
            return await ReadAsync(person, limit.Token, only, service);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>What a calendar of theirs starts as.</summary>
    internal static short SharingOf(ISettings settings, string? signIn) => (signIn is null ? HomeSettings.NewCalendarSharing.Of(HomeSettings.NewCalendarSharing.Usual) : settings.Get(HomeSettings.NewCalendarSharing, Whom.Person(signIn))) switch
    {
        "everything" => CalendarEntity.Full,
        "nothing" => CalendarEntity.NotShared,
        _ => CalendarEntity.Busy,
    };

    private async Task ListAsync(CalendarLink link, Guid person, ConnectionEntity connection, CancellationToken ct)
    {
        var found = (await link.CalendarsAsync(connection, ct)).Select(c => c with { Id = link.Prefix + c.Id }).ToList();

        var chosen = SharingOf(settings, await db.People.Where(p => p.Id == person).Select(p => p.Subject).FirstOrDefaultAsync(ct));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillConnectedAsync(connection, ct)) return;
        // One listed twice is one, as it was said last.
        await db.UpsertAllAsync(found.GroupBy(f => f.Id).Select(f => f.Last()).OrderBy(f => f.Id, StringComparer.Ordinal).Select(c => new CalendarEntity
        {
            Id = Guid.CreateVersion7(), PersonId = person, SourceId = c.Id, Name = c.Name, IsMain = c.Main, IsListed = true,
            // As they've said a new one starts; one whose it can't be told, nothing of it until they say. Those there keep their choice.
            Sharing = c.Theirs ? chosen : CalendarEntity.NotShared,
        }), ct, on: c => new { c.PersonId, c.SourceId }, change: c => new { c.Name, c.IsMain, c.IsListed });

        var ids = found.Select(f => f.Id).ToList();
        var gone = db.Calendars.ComingFrom(link.Service).Where(c => c.PersonId == person && !ids.Contains(c.SourceId));
        await db.CalendarEvents.Where(e => gone.Any(c => c.Id == e.CalendarId)).ExecuteDeleteAsync(ct);
        await gone.Where(c => c.IsListed).ExecuteUpdateAsync(c => c.SetProperty(x => x.IsListed, false).SetProperty(x => x.ReadAt, (DateTimeOffset?)null), ct);
        await transaction.CommitAsync(ct);
    }

    private async Task CopyAsync(CalendarLink link, CalendarEntity calendar, ConnectionEntity connection, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var events = await link.EventsAsync(connection, calendar, now.AddDays(-Back), now.AddDays(Ahead), ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillConnectedAsync(connection, ct)) return;
        // They may have chosen to share less while it was being read: then this isn't for keeping.
        var held = await db.Calendars.AsNoTracking().Where(c => c.Id == calendar.Id).ForUpdate().ToListAsync(ct);
        if (held is not [{ IsListed: true } asNow] || asNow.Sharing != calendar.Sharing) return;
        await db.CalendarEvents.Where(e => e.CalendarId == calendar.Id).ExecuteDeleteAsync(ct);
        db.CalendarEvents.AddRange(events);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        await db.Calendars.Where(c => c.Id == calendar.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.ReadAt, now), ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Held until this is kept, so one being disconnected takes this with it.</summary>
    private async Task<bool> StillConnectedAsync(ConnectionEntity connection, CancellationToken ct) =>
        await db.Connections.Where(c => c.Id == connection.Id).ForShare().Select(c => c.Id).ToListAsync(ct) is [_];

    /// <summary>To fit, without what the database can't keep, and never half an emoji.</summary>
    internal static string Cut(string text, int most) => CalendarLink.Cut(text, most);
}

/// <summary>Reads everyone's again every so often (<see cref="ServerSettings.CalendarRefresh"/>); a new connection's within half a minute, and one whose choice has changed within two.</summary>
internal sealed class CalendarWatch(IServiceScopeFactory scopes, ISettings settings, TimeProvider clock, ILogger<CalendarWatch> log) : BackgroundService
{
    private static readonly TimeSpan Unread = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> tried = new();

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        try
        {
            do
            {
                try
                {
                    await RoundAsync(stopping);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Couldn't read the calendars; trying again soon.");
                }
            }
            while (await timer.WaitForNextTickAsync(stopping));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    internal async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var all = new List<(Guid Id, Guid Person, string Service, bool Waiting)>();
        foreach (var link in scope.ServiceProvider.GetServices<CalendarLink>())
        {
            var theirs = db.Calendars.ComingFrom(link.Service);
            var service = link.Service;
            all.AddRange((await db.Connections.AsNoTracking().Where(c => c.Service == service && c.PersonId != null && c.State != ConnectionEntity.NeedsAgain)
                .Select(c => new { c.Id, Person = c.PersonId!.Value, Waiting = theirs.Any(x => x.PersonId == c.PersonId && x.IsListed && x.Sharing != CalendarEntity.NotShared && x.ReadAt == null) }).ToListAsync(ct))
                .Select(c => (c.Id, c.Person, service, c.Waiting)));
        }

        var now = clock.GetUtcNow();
        var due = all.Where(c => !tried.TryGetValue(c.Id, out var last) || now - last >= (c.Waiting ? Unread : settings.Get(ServerSettings.CalendarRefresh))).ToList();
        foreach (var gone in tried.Keys.Except(all.Select(c => c.Id))) tried.TryRemove(gone, out _);
        if (due.Count == 0) return;
        await Telemetry.RoundAsync("home", "read calendars", async () =>
        {
            foreach (var one in due)
            {
                tried[one.Id] = now;
                await using var each = scopes.CreateAsyncScope();
                try
                {
                    await each.ServiceProvider.GetRequiredService<CalendarReader>().ReadAsync(one.Person, ct, service: one.Service);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // One person's trouble isn't the next one's.
                    log.LogWarning(ex, "Couldn't keep someone's calendars; trying again in {Minutes} minutes.", settings.Get(ServerSettings.CalendarRefresh).TotalMinutes);
                }
            }
        });
    }
}
