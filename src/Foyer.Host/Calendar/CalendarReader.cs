using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Calendar;

/// <summary>
/// Copies people's calendars from Microsoft 365: a week back and three months ahead. The owner's choice is applied to what's asked for,
/// so what they don't share is neither read nor kept. One that can't be read keeps its last copy.
/// </summary>
internal sealed class CalendarReader(HomeDbContext db, ConnectionStore connections, Microsoft365Link microsoft, TimeProvider clock)
{
    private const int Back = 7, Ahead = 92, MostPages = 20;

    /// <summary>Reads all of someone's. False when the service didn't answer for one of them.</summary>
    public async Task<bool> ReadAsync(Guid person, CancellationToken ct)
    {
        if (await connections.FindAsync(ConnectionStore.Microsoft365, person, ct) is not { } connection || connection.State == ConnectionEntity.NeedsAgain) return false;
        var whole = true;
        try
        {
            await ListAsync(person, connection, ct);
            foreach (var calendar in await db.Calendars.AsNoTracking().Where(c => c.PersonId == person && c.Sharing != CalendarEntity.NotShared).ToListAsync(ct))
            {
                try
                {
                    await CopyAsync(calendar, connection, ct);
                }
                catch (ConnectionException ex) when (!ex.Again)
                {
                    whole = false;
                }
            }
        }
        catch (ConnectionException)
        {
            // Connections says what's wrong, and what to do.
            return false;
        }

        return whole;
    }

    private async Task ListAsync(Guid person, ConnectionEntity connection, CancellationToken ct)
    {
        var found = new List<(string Id, string Name, bool Main)>();
        await foreach (var c in AllAsync(connection, "me/calendars?$select=id,name,isDefaultCalendar&$top=100", ct))
        {
            if (Text(c, "id") is { Length: <= 500 } id) found.Add((id, Cut(Text(c, "name") ?? "Calendar", 200), c.TryGetProperty("isDefaultCalendar", out var main) && main.ValueKind == JsonValueKind.True));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillConnectedAsync(connection, ct)) return;
        foreach (var (id, name, main) in found.OrderBy(f => f.Id, StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO home.calendars (id, person_id, source_id, name, is_main, sharing) VALUES ({Guid.CreateVersion7()}, {person}, {id}, {name}, {main}, {CalendarEntity.Busy})
                ON CONFLICT (person_id, source_id) DO UPDATE SET name = excluded.name, is_main = excluded.is_main
                """, ct);
        }

        var ids = found.Select(f => f.Id).ToList();
        await db.Calendars.Where(c => c.PersonId == person && !ids.Contains(c.SourceId)).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task CopyAsync(CalendarEntity calendar, ConnectionEntity connection, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (from, to) = (Day(now.AddDays(-Back)), Day(now.AddDays(Ahead)));
        // What isn't shared isn't even asked for.
        var details = calendar.Sharing == CalendarEntity.Full ? ",subject,location,sensitivity" : "";
        var events = new List<CalendarEventEntity>();
        await foreach (var e in AllAsync(connection, $"me/calendars/{Uri.EscapeDataString(calendar.SourceId)}/calendarView?startDateTime={from}&endDateTime={to}&$select=start,end,isAllDay,showAs,isCancelled{details}&$top=200", ct))
        {
            if (Read(e, calendar) is { } read) events.Add(read);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillConnectedAsync(connection, ct)) return;
        // They may have chosen to share less while it was being read: then this isn't for keeping.
        var held = await db.Calendars.FromSql($"SELECT * FROM home.calendars WHERE id = {calendar.Id} FOR UPDATE").AsNoTracking().ToListAsync(ct);
        if (held is not [{ } asNow] || asNow.Sharing != calendar.Sharing) return;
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
        var full = calendar.Sharing == CalendarEntity.Full && (Text(e, "sensitivity") is null or "normal" or "personal");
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

    private async IAsyncEnumerable<JsonElement> AllAsync(ConnectionEntity connection, string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        for (var (page, next) = (0, (string?)path); next is not null && page < MostPages; page++)
        {
            using var answer = await microsoft.GetAsync(connection, next, ct);
            // Not a list: better the copy there is than an empty one.
            if (answer.RootElement.ValueKind != JsonValueKind.Object || !answer.RootElement.TryGetProperty("value", out var items) || items.ValueKind != JsonValueKind.Array) throw new ConnectionException("Microsoft isn't answering as expected.");
            foreach (var item in items.EnumerateArray()) if (item.ValueKind == JsonValueKind.Object) yield return item;
            next = Text(answer.RootElement, "@odata.nextLink") is { } link ? microsoft.PathOf(link) ?? throw new ConnectionException("Microsoft isn't answering as expected.") : null;
        }
    }

    private static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture);
    private static string Cut(string text, int most) => text.Length > most ? text[..most] : text;
    private static bool Is(JsonElement from, string name) => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static string? Text(JsonElement from, string name) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Graph gives times in UTC unless asked otherwise, without saying so in the time itself.</summary>
    private static DateTimeOffset? When(JsonElement e, string name) =>
        e.TryGetProperty(name, out var at) && Text(at, "timeZone") == "UTC" && DateTimeOffset.TryParse(Text(at, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null;
}

/// <summary>Reads everyone's again every 15 minutes, and a new connection's within half a minute.</summary>
internal sealed class CalendarWatch(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CalendarWatch> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(15);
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

    private async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Connections.AsNoTracking()
            .Where(c => c.Service == ConnectionStore.Microsoft365 && c.PersonId != null && c.State != ConnectionEntity.NeedsAgain).Select(c => new { c.Id, Person = c.PersonId!.Value }).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var due = all.Where(c => !tried.TryGetValue(c.Id, out var last) || now - last >= Every).ToList();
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
                    log.LogWarning(ex, "Couldn't keep someone's calendars; trying again in {Minutes} minutes.", Every.TotalMinutes);
                }
            }
        });
    }
}
