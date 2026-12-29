using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Calendar;

/// <summary>
/// Copies people's calendars from Microsoft 365: six weeks back, which is all of this month as a grid, and three months ahead. The owner's choice is applied to what's asked for,
/// so what they don't share is neither read nor kept. One that can't be read keeps its last copy.
/// </summary>
internal sealed class CalendarReader(HomeDbContext db, ConnectionStore connections, Microsoft365Link microsoft, ISettings settings, TimeProvider clock, ILogger<CalendarReader> log)
{
    public const int Back = 45, Ahead = 92;
    private const int MostPages = 28;

    /// <summary>Whether all of a day is read, wherever the person looking is: the days at each end may only be in part.</summary>
    public static bool Covers(DateOnly day, DateOnly today) => day > today.AddDays(-Back) && day < today.AddDays(Ahead - 1);

    /// <summary>Reads all of someone's, or only one. False when any of it couldn't be.</summary>
    public async Task<bool> ReadAsync(Guid person, CancellationToken ct, Guid? only = null)
    {
        if (await connections.FindAsync(ConnectionStore.Microsoft365, person, ct) is not { } connection || connection.State == ConnectionEntity.NeedsAgain) return false;
        var whole = true;
        try
        {
            if (only is null) await ListAsync(person, connection, ct);
            // The longest unread first, so one that always fails doesn't keep the rest waiting.
            foreach (var calendar in await db.Calendars.AsNoTracking().Where(c => c.PersonId == person && c.Address == null && c.IsListed && c.Sharing != CalendarEntity.NotShared && (only == null || c.Id == only))
                .OrderBy(c => c.ReadAt != null).ThenBy(c => c.ReadAt).ThenBy(c => c.Id).ToListAsync(ct))
            {
                try
                {
                    await CopyAsync(calendar, connection, ct);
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
    public async Task<bool> ReadSoonAsync(Guid person, CancellationToken ct, Guid? only = null)
    {
        using var longest = new CancellationTokenSource(settings.Get(ServerSettings.CalendarWait), clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, longest.Token);
        try
        {
            return await ReadAsync(person, limit.Token, only);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private async Task ListAsync(Guid person, ConnectionEntity connection, CancellationToken ct)
    {
        var all = new List<(string Id, string Name, bool Main, string? Owner)>();
        await foreach (var c in AllAsync(connection, "me/calendars?$select=id,name,isDefaultCalendar,owner&$top=100", false, ct))
        {
            if (Text(c, "id") is { Length: > 0 and <= 500 } id) all.Add((id, Cut(Text(c, "name") ?? "Calendar", 200), Is(c, "isDefaultCalendar"), c.TryGetProperty("owner", out var owner) ? Text(owner, "address") : null));
        }

        // Everyone has a main one: without it this isn't an answer, and nobody's choices go by it.
        if (all.Where(c => c.Main).Take(2).ToList() is not [{ } main]) throw new ConnectionException("Microsoft isn't answering as expected.");
        // Outlook also lists what other people share with them. Those are their owners' to share here, each from their own account.
        var found = all.Where(c => c.Main || c.Owner is null || main.Owner is null || string.Equals(c.Owner, main.Owner, StringComparison.OrdinalIgnoreCase)).ToList();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillConnectedAsync(connection, ct)) return;
        foreach (var c in found.OrderBy(f => f.Id, StringComparer.Ordinal))
        {
            // Whose it is can't be told: nothing of it, until they say.
            var begins = c.Main || (c.Owner is not null && main.Owner is not null) ? CalendarEntity.Busy : CalendarEntity.NotShared;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO home.calendars (id, person_id, source_id, name, is_main, sharing, is_listed) VALUES ({Guid.CreateVersion7()}, {person}, {c.Id}, {c.Name}, {c.Main}, {begins}, true)
                ON CONFLICT (person_id, source_id) DO UPDATE SET name = excluded.name, is_main = excluded.is_main, is_listed = true
                """, ct);
        }

        var ids = found.Select(f => f.Id).ToList();
        await db.CalendarEvents.Where(e => db.Calendars.Any(c => c.Id == e.CalendarId && c.PersonId == person && c.Address == null && !ids.Contains(c.SourceId))).ExecuteDeleteAsync(ct);
        await db.Calendars.Where(c => c.PersonId == person && c.Address == null && c.IsListed && !ids.Contains(c.SourceId)).ExecuteUpdateAsync(c => c.SetProperty(x => x.IsListed, false).SetProperty(x => x.ReadAt, (DateTimeOffset?)null), ct);
        await transaction.CommitAsync(ct);
    }

    private async Task CopyAsync(CalendarEntity calendar, ConnectionEntity connection, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (from, to) = (Day(now.AddDays(-Back)), Day(now.AddDays(Ahead)));
        // What isn't shared isn't even asked for.
        var details = calendar.Sharing == CalendarEntity.Full ? ",subject,location,sensitivity" : "";
        var events = new List<CalendarEventEntity>();
        await foreach (var e in AllAsync(connection, $"me/calendars/{Uri.EscapeDataString(calendar.SourceId)}/calendarView?startDateTime={from}&endDateTime={to}&$select=start,end,isAllDay,showAs,isCancelled{details}&$top=200", true, ct))
        {
            if (Read(e, calendar) is { } read) events.Add(read);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillConnectedAsync(connection, ct)) return;
        // They may have chosen to share less while it was being read: then this isn't for keeping.
        var held = await db.Calendars.FromSql($"SELECT * FROM home.calendars WHERE id = {calendar.Id} FOR UPDATE").AsNoTracking().ToListAsync(ct);
        if (held is not [{ IsListed: true } asNow] || asNow.Sharing != calendar.Sharing) return;
        await db.CalendarEvents.Where(e => e.CalendarId == calendar.Id).ExecuteDeleteAsync(ct);
        db.CalendarEvents.AddRange(events);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        await db.Calendars.Where(c => c.Id == calendar.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.ReadAt, now), ct);
        await transaction.CommitAsync(ct);
    }

    internal static CalendarEventEntity? Read(JsonElement e, CalendarEntity calendar)
    {
        if (Is(e, "isCancelled") || When(e, "start") is not { } start || When(e, "end") is not { } end || end < start) return null;
        // Marked private, personal or confidential, or not said: only that they're busy.
        var full = calendar.Sharing == CalendarEntity.Full && Text(e, "sensitivity") == "normal";
        // Something they're free for, like a birthday, says nothing when all it can say is "busy".
        if (!full && (Text(e, "showAs") is "free" or "workingElsewhere")) return null;
        return new()
        {
            Id = Guid.CreateVersion7(), CalendarId = calendar.Id, StartsAt = start, EndsAt = end, AllDay = Is(e, "isAllDay"),
            Title = full ? Cut(Text(e, "subject") is { Length: > 0 } said ? said : "No title", 300) : null,
            Place = full && e.TryGetProperty("location", out var where) && Text(where, "displayName") is { Length: > 0 } place ? Cut(place, 300) : null,
        };
    }

    /// <summary>Held until this is kept, so one being disconnected takes this with it.</summary>
    private async Task<bool> StillConnectedAsync(ConnectionEntity connection, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM home.connections WHERE id = {connection.Id} FOR SHARE").ToListAsync(ct) is [_];

    private async IAsyncEnumerable<JsonElement> AllAsync(ConnectionEntity connection, string path, bool one, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var next = path;
        for (var page = 0; next is not null; page++)
        {
            // Part of a calendar would look like all of it.
            if (page == MostPages) throw new ConnectionException("There's too much in it to read.", onlyThis: true);
            using var answer = await microsoft.GetAsync(connection, next, ct, one);
            // Not a list: better the copy there is than an empty one.
            if (answer.RootElement.ValueKind != JsonValueKind.Object || !answer.RootElement.TryGetProperty("value", out var items) || items.ValueKind != JsonValueKind.Array) throw new ConnectionException("Microsoft isn't answering as expected.");
            foreach (var item in items.EnumerateArray()) if (item.ValueKind == JsonValueKind.Object) yield return item;
            next = Text(answer.RootElement, "@odata.nextLink") is { } link ? microsoft.PathOf(link) ?? throw new ConnectionException("Microsoft isn't answering as expected.") : null;
        }
    }

    private static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture);

    /// <summary>To fit, without what the database can't keep, and never half an emoji.</summary>
    internal static string Cut(string text, int most)
    {
        text = text.Replace("\0", "", StringComparison.Ordinal);
        return text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];
    }

    private static bool Is(JsonElement from, string name) => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static string? Text(JsonElement from, string name)
    {
        if (from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // Half an emoji: not something that can be read.
            return null;
        }
    }

    /// <summary>Graph gives times in UTC unless asked otherwise, without saying so in the time itself.</summary>
    private static DateTimeOffset? When(JsonElement e, string name) =>
        e.TryGetProperty(name, out var at) && Text(at, "timeZone") == "UTC" && DateTimeOffset.TryParse(Text(at, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null;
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
        var all = await db.Connections.AsNoTracking().Where(c => c.Service == ConnectionStore.Microsoft365 && c.PersonId != null && c.State != ConnectionEntity.NeedsAgain)
            .Select(c => new { c.Id, Person = c.PersonId!.Value, Waiting = db.Calendars.Any(x => x.PersonId == c.PersonId && x.Address == null && x.IsListed && x.Sharing != CalendarEntity.NotShared && x.ReadAt == null) }).ToListAsync(ct);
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
                    await each.ServiceProvider.GetRequiredService<CalendarReader>().ReadAsync(one.Person, ct);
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
