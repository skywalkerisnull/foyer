using System.Net;
using System.Security.Cryptography;
using System.Text;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Calendar;

/// <summary>
/// Calendars added by their address on the web: a school's, a club's, one of Google's. The address is kept encrypted and is never shown, logged or traced,
/// since whoever has it can often read the calendar. It's fetched only from the internet (<see cref="SafeHttp"/>). One that can't be read keeps its last copy.
/// </summary>
internal sealed class WebCalendars(HomeDbContext db, IHttpClientFactory http, IDataProtectionProvider keys, ISettings settings, TimeProvider clock, IZones zones, ILogger<WebCalendars> log)
{
    public const string Client = "web-calendars";
    private const int LongestAddress = 2000, LongestName = 60;

    /// <summary>On a request whose address isn't to be written down.</summary>
    public static readonly HttpRequestOptionsKey<bool> Secret = new("foyer.secret-address");

    private readonly IDataProtector protector = keys.CreateProtector("foyer.calendars.v1");

    /// <summary>Why it can't be read, in words for its owner.</summary>
    private sealed class Unreadable(string message) : Exception(message);

    public async Task<CalendarEntity> AddAsync(Guid person, string typed, string name, short sharing, CancellationToken ct)
    {
        if (name.Trim().Length > LongestName) throw RpcErrors.Invalid("name", $"Use {LongestName} characters at most.");
        if (AddressOf(typed) is not { } address) throw RpcErrors.Invalid("address", "Paste the calendar's whole address. It starts with https:// or webcal://.");
        // Before it's fetched, so nobody waits to be told.
        await CheckAsync(address, person, ct);
        var calendar = new CalendarEntity { Id = Guid.CreateVersion7(), PersonId = person, SourceId = "", Name = "", Sharing = sharing, IsListed = true, Address = protector.Protect(address.AbsoluteUri) };
        calendar.SourceId = $"web:{calendar.Id}";
        WebCalendarText.Found found;
        try
        {
            found = await FetchAsync(address, calendar, ct);
        }
        catch (Unreadable ex)
        {
            throw RpcErrors.Invalid("address", ex.Message);
        }

        calendar.Name = CalendarReader.Cut(name.Trim() is { Length: > 0 } said ? said : found.Name?.Trim() is { Length: > 0 } own ? own : address.Host, LongestName);
        if (sharing != CalendarEntity.NotShared) calendar.ReadAt = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One at a time for each person, so two at once can't pass the most there may be.
        if (await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM home.people WHERE id = {person} FOR UPDATE").ToListAsync(ct) is not [_]) throw RpcErrors.NotFound("Person");
        await CheckAsync(address, person, ct);
        db.Calendars.Add(calendar);
        await db.SaveChangesAsync(ct);
        db.CalendarEvents.AddRange(found.Events);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return calendar;
    }

    private async Task CheckAsync(Uri address, Guid person, CancellationToken ct)
    {
        var there = await db.Calendars.AsNoTracking().Where(c => c.PersonId == person && c.Address != null).ToListAsync(ct);
        if (settings.Get(ServerSettings.WebCalendarsEach) is var most && there.Count >= most) throw RpcErrors.Invalid("address", $"You have {there.Count} {(there.Count == 1 ? "calendar" : "calendars")} from the web, the most there can be. Remove one first.");
        if (there.FirstOrDefault(c => AddressOf(c) == address) is { } same) throw RpcErrors.Invalid("address", $"You have this one already: {same.Name}.");
    }

    /// <summary>Reads it again. False when it couldn't be; its owner is told why, and what there was stays.</summary>
    public async Task<bool> ReadAsync(Guid id, CancellationToken ct)
    {
        if (await db.Calendars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.Address != null, ct) is not { } calendar || calendar.Sharing == CalendarEntity.NotShared) return false;
        try
        {
            var found = await FetchAsync(AddressOf(calendar) ?? throw new Unreadable("Remove it and add it again."), calendar, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Its owner may have removed it, or chosen to share less, while it was being read: then this isn't for keeping.
            if (await db.Calendars.FromSql($"SELECT * FROM home.calendars WHERE id = {id} FOR UPDATE").AsNoTracking().ToListAsync(ct) is not [{ } now] || now.Sharing != calendar.Sharing) return false;
            await db.CalendarEvents.Where(e => e.CalendarId == id).ExecuteDeleteAsync(ct);
            db.CalendarEvents.AddRange(found.Events);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            var at = clock.GetUtcNow();
            await db.Calendars.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.ReadAt, at).SetProperty(x => x.Problem, (string?)null), ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (Unreadable ex)
        {
            await db.Calendars.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Problem, ex.Message), ct);
            return false;
        }
    }

    /// <summary>The same for a page that's waiting: a few seconds at most, and the next round does it if that isn't enough.</summary>
    public async Task<bool> ReadSoonAsync(Guid id, CancellationToken ct)
    {
        using var longest = new CancellationTokenSource(settings.Get(ServerSettings.CalendarWait), clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, longest.Token);
        try
        {
            return await ReadAsync(id, limit.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private async Task<WebCalendarText.Found> FetchAsync(Uri address, CalendarEntity calendar, CancellationToken ct)
    {
        string text;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Options.Set(Secret, true);
            request.Headers.Accept.ParseAdd("text/calendar, */*;q=0.5");
            using var answer = await http.CreateClient(Client).SendAsync(request, ct);
            if (!answer.IsSuccessStatusCode)
            {
                throw new Unreadable(answer.StatusCode switch
                {
                    HttpStatusCode.NotFound or HttpStatusCode.Gone => "There's no calendar at that address. It may have been changed or taken away.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "That calendar isn't open to whoever has its address. Look for its secret or public address, ending in .ics.",
                    _ => "That address isn't answering as it should. Try again later.",
                });
            }

            // The format is always UTF-8, whatever is said of it.
            text = Encoding.UTF8.GetString(await answer.Content.ReadAsByteArrayAsync(ct));
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new Unreadable("That's too big to be read.");
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new Unreadable("That address can't be reached. Check it, or try again later.");
        }

        if (!WebCalendarText.IsCalendar(text)) throw new Unreadable("That's a web page or a file, not a calendar. Look for an address ending in .ics.");
        var now = clock.GetUtcNow();
        var found = WebCalendarText.Read(text, calendar.Id, calendar.Sharing == CalendarEntity.Full, now.AddDays(-CalendarReader.Back), now.AddDays(CalendarReader.Ahead), zones.Home, settings.Get(ServerSettings.WebCalendarEvents))
            ?? throw new Unreadable("There's too much in that calendar to be read.");
        if (found.Unread > 0) log.LogWarning("{Count} events of a calendar from the web couldn't be read; the others are.", found.Unread);
        // Nothing of it shared: it was only to see that it's there.
        return calendar.Sharing == CalendarEntity.NotShared ? found with { Events = [] } : found;
    }

    /// <summary>webcal is what an address says to open a calendar program with. Nothing is asked for in the open.</summary>
    internal static Uri? AddressOf(string typed)
    {
        typed = typed.Trim();
        if (typed.Length > LongestAddress || !Uri.TryCreate(typed, UriKind.Absolute, out var said) || said.Scheme is not ("https" or "http" or "webcal" or "webcals") || said.Host.Length == 0 || said.UserInfo.Length > 0) return null;
        return said.Scheme == "https" ? said : new UriBuilder(said) { Scheme = "https", Port = said.IsDefaultPort || said.Port is -1 or 80 ? -1 : said.Port }.Uri;
    }

    private Uri? AddressOf(CalendarEntity calendar)
    {
        try
        {
            return new(protector.Unprotect(calendar.Address!));
        }
        catch (CryptographicException)
        {
            // Foyer's keys have been lost or replaced.
            return null;
        }
    }
}

/// <summary>Reads each again every so often (<see cref="ServerSettings.WebCalendarRefresh"/>), and one whose choice has changed within ten minutes. All of them as Foyer starts: a new version may read more days.</summary>
internal sealed class WebCalendarWatch(IServiceScopeFactory scopes, ISettings settings, TimeProvider clock, CalendarReach reach, ILogger<WebCalendarWatch> log) : BackgroundService
{
    private static readonly TimeSpan Unread = TimeSpan.FromMinutes(10);
    private readonly Dictionary<Guid, DateTimeOffset> tried = [];

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    await RoundAsync(stopping);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Couldn't read the calendars from the web; trying again soon.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    internal async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Calendars.AsNoTracking().Where(c => c.Address != null && c.Sharing != CalendarEntity.NotShared)
            .OrderBy(c => c.ReadAt != null).ThenBy(c => c.ReadAt).Select(c => new { c.Id, c.ReadAt }).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var gone in tried.Keys.Except(all.Select(c => c.Id)).ToList()) tried.Remove(gone);
        var due = all.Where(c => (c.ReadAt is null || c.ReadAt < reach.Began || now - c.ReadAt >= settings.Get(ServerSettings.WebCalendarRefresh)) && (!tried.TryGetValue(c.Id, out var last) || now - last >= (c.ReadAt is null ? Unread : settings.Get(ServerSettings.WebCalendarRefresh)))).ToList();
        if (due.Count == 0) return;
        await Telemetry.RoundAsync("home", "read web calendars", async () =>
        {
            foreach (var one in due)
            {
                tried[one.Id] = now;
                await using var each = scopes.CreateAsyncScope();
                try
                {
                    await each.ServiceProvider.GetRequiredService<WebCalendars>().ReadAsync(one.Id, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Couldn't keep a calendar from the web; trying again later.");
                }
            }
        });
    }
}
