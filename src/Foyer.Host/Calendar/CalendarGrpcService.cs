using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Calendar;

[Authorize(Policy = Policies.Member)]
internal sealed class CalendarGrpcService(HomeDbContext db, ConnectionStore connections, CalendarReader reader, WebCalendars web, IEnumerable<CalendarLink> links, PersonDirectory people, PartsGateway gateway, ISettings settings, TimeProvider clock, IZones zones, CalendarReach reach, Moving.MovingJobs moving, IAuthorizationService authorization) : CalendarService.CalendarServiceBase
{
    /// <summary>Parts are asked for a day more at each end.</summary>
    private const int Most = IDates.MostDays - 2;

    public override async Task<ListCalendarEntriesResponse> ListCalendarEntries(ListCalendarEntriesRequest request, ServerCallContext context)
    {
        if (!TryDay(request.FirstDay, out var first)) throw RpcErrors.Invalid("first_day", "Give a day, like 2026-12-27.");
        if (!TryDay(request.LastDay, out var last) || last < first || last.DayNumber - first.DayNumber >= Most) throw RpcErrors.Invalid("last_day", $"Give a day from the first on, {Most} days at most.");
        var ct = context.CancellationToken;
        var (home, zone) = (zones.Home, await zones.OfAsync(context.GetHttpContext().User, ct));
        // Parts go by the house's clock: away from it, something late or early is on another day.
        var away = !home.HasSameRules(zone);
        var asked = gateway.CalendarAsync(first.AddDays(away ? -1 : 0), last.AddDays(away ? 1 : 0), context.GetHttpContext().User, ct);
        // A day wider at each end than any zone needs; which day each is on is settled below.
        var (from, to) = (Midnight(first).AddDays(-1), Midnight(last).AddDays(2));
        var kept = await (from e in db.CalendarEvents.AsNoTracking()
                          join c in db.Reachable() on e.CalendarId equals c.Id
                          join p in db.People on c.PersonId equals p.Id
                          // Only while they're connected, so what they can no longer see to is never on show.
                          where e.StartsAt < to && e.EndsAt >= @from && c.IsListed
                          select new { Event = e, p.Id, p.Name, Calendar = c.Address != null ? c.Name : "", c.Sharing, c.ReadAt, c.SourceId, Web = c.Address != null, CalendarId = c.Id }).ToListAsync(ct);
        // Why one says only "Busy" is for whose it is, and nobody else.
        var me = await MeAsync(context);
        var entries = new List<(int Kind, TimeOnly At, CalendarEntry Entry)>();
        foreach (var k in kept)
        {
            var (starts, ends) = k.Event.AllDay ? (k.Event.StartsAt.UtcDateTime, k.Event.EndsAt.UtcDateTime) : (TimeZoneInfo.ConvertTime(k.Event.StartsAt, zone).DateTime, TimeZoneInfo.ConvertTime(k.Event.EndsAt, zone).DateTime);
            // Until midnight is the day before, not the next one too.
            var firstDay = DateOnly.FromDateTime(starts);
            var lastDay = DateOnly.FromDateTime(ends > starts ? ends.AddTicks(-1) : ends);
            if (lastDay < first || firstDay > last) continue;
            var entry = new CalendarEntry
            {
                FirstDay = Say(firstDay), LastDay = Say(lastDay), Title = k.Event.Title ?? "", Detail = k.Event.Place ?? "", PersonId = k.Id.ToString(), PersonName = k.Name, CalendarName = k.Calendar,
                StartTime = k.Event.AllDay ? null : k.Event.StartsAt.ToTimestamp(), EndTime = k.Event.AllDay ? null : k.Event.EndsAt.ToTimestamp(),
            };
            if (k.Id == me && Hidden(k.Sharing, k.ReadAt, k.Event.Title) is not CalendarHidden.Unspecified and var why)
            {
                entry.Hidden = why;
                if (why == CalendarHidden.ByChoice) entry.CalendarId = k.CalendarId.ToString();
                else entry.PrivateIn = k.Web ? "" : k.SourceId.StartsWith(ConnectionStore.GooglePrefix, StringComparison.Ordinal) ? "Google" : "Outlook";
            }

            entries.Add((k.Event.AllDay ? 0 : 1, TimeOnly.FromDateTime(starts), entry));
        }

        var parts = await asked;
        foreach (var part in parts)
        {
            foreach (var item in part.Answer ?? [])
            {
                var at = item.Time is { } t ? At(item.Day, t, home) : (DateTimeOffset?)null;
                var local = at is { } moment ? TimeZoneInfo.ConvertTime(moment, zone).DateTime : item.Day.ToDateTime(TimeOnly.MinValue);
                var day = DateOnly.FromDateTime(local);
                if (day < first || day > last) continue;
                entries.Add((at is null ? 2 : 1, TimeOnly.FromDateTime(local), new()
                {
                    FirstDay = Say(day), LastDay = Say(day), Title = item.Title, Detail = item.Detail, Part = part.Part.Id, Path = item.Path,
                    StartTime = at?.ToTimestamp(), EndTime = item is { Time: { } begins, Until: { } ends } && ends >= begins ? At(item.Day, ends, home).ToTimestamp() : null,
                    Bins = { AroundGrpcService.Bins(item) },
                }));
            }
        }

        // The move and its jobs: Foyer's own, and never a child's or an assistant's to know (ADR-0027).
        var caller = context.GetHttpContext();
        if (!caller.User.IsAssistant() && !caller.Request.Headers.ContainsKey(AssistantCall.Header) && CalendarShown.Shows(CalendarShown.Moving, settings, caller.User) && (await authorization.AuthorizeAsync(caller.User, Policies.Adult)).Succeeded)
        {
            var without = CalendarShown.Without(CalendarShown.Moving, settings, caller.User).ToHashSet(StringComparer.Ordinal);
            entries.AddRange((await moving.OnAsync(first, last, caller.User, ct)).Where(m => m.Kinds?.Any(without.Contains) != true)
                .Select(m => (2, TimeOnly.MinValue, new CalendarEntry { FirstDay = Say(m.Day), LastDay = Say(m.Day), Title = m.Title, Detail = m.Detail, Part = CalendarShown.Moving.Id, Path = m.Path })));
        }

        var before = clock.GetUtcNow() - ServerSettings.LateOf(settings);
        var behind = await (from c in db.Reachable().AsNoTracking()
                            join p in db.People on c.PersonId equals p.Id
                            where c.IsListed && c.Address == null && c.Sharing != CalendarEntity.NotShared && (c.ReadAt == null || c.ReadAt < before)
                            group c by p.Name into g
                            select new { g.Key, Read = g.Any(c => c.ReadAt == null) ? null : g.Min(c => c.ReadAt) }).ToListAsync(ct);
        var hours = clock.GetUtcNow() - ServerSettings.WebLateOf(settings);
        var webBehind = await db.Calendars.AsNoTracking().Where(c => c.Address != null && c.Sharing != CalendarEntity.NotShared && (c.ReadAt == null || c.ReadAt < hours))
            .OrderBy(c => c.Name).Join(db.People, c => c.PersonId, p => p.Id, (c, p) => new { c.Name, Person = p.Name, c.ReadAt }).ToListAsync(ct);
        // Connected, and not even its list has been read.
        var waiting = new List<string>();
        foreach (var service in ConnectionStore.WithCalendars)
        {
            var listed = db.Calendars.ComingFrom(service);
            waiting.AddRange(await db.Connections.AsNoTracking().Where(x => x.Service == service && x.PersonId != null && !listed.Any(c => c.PersonId == x.PersonId))
                .Join(db.People, x => x.PersonId, p => p.Id, (x, p) => p.Name).ToListAsync(ct));
        }

        waiting = [.. waiting.Distinct().Order(StringComparer.Ordinal)];
        // Said once of someone, however much of theirs is behind.
        behind.RemoveAll(b => waiting.Contains(b.Key));
        var copies = await db.Reachable().AsNoTracking().Where(c => c.IsListed && c.Sharing != CalendarEntity.NotShared).Select(c => c.ReadAt).ToListAsync(ct);
        var unsure = waiting.Count > 0 || copies.Contains(null) || parts.Any(p => p.Answer is null);
        var unread = Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(first.AddDays).Where(d => unsure || copies.Any(c => !reach.Has(d, c!.Value, zone)));
        return new()
        {
            // The order parts and calendars gave stays, for things at the same time.
            Entries = { entries.OrderBy(e => e.Entry.FirstDay, StringComparer.Ordinal).ThenBy(e => e.Kind).ThenBy(e => e.At).Select(e => e.Entry) },
            UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) },
            UnreadDays = { unread.Select(Say) },
            Behind = { waiting.Select(n => new CalendarBehind { PersonName = n }), behind.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => new CalendarBehind { PersonName = b.Key, ReadTime = b.Read?.ToTimestamp() }), webBehind.Select(b => new CalendarBehind { PersonName = b.Person, CalendarName = b.Name, ReadTime = b.ReadAt?.ToTimestamp() }) },
        };
    }

    public override async Task<ListCalendarsResponse> ListCalendars(ListCalendarsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (await MeAsync(context) is not { } me) return new() { Offered = { (await links.OfferedAsync(context.CancellationToken)).Select(l => l.Name) } };
        var connected = new List<CalendarLink>();
        foreach (var link in links)
        {
            if (await connections.FindAsync(link.Service, me, ct) is not null) connected.Add(link);
        }

        var mine = await MineAsync(me, ct);
        // Just connected: they needn't wait for the next round to choose.
        if (connected.Where(l => !mine.Any(c => Of(c) == l.Service)).ToList() is { Count: > 0 } unlisted)
        {
            foreach (var link in unlisted) await reader.ReadSoonAsync(me, ct, service: link.Service);
            mine = await MineAsync(me, ct);
        }

        return new()
        {
            Connected = connected.Count > 0, Calendars = { mine.Select(ToContract) },
            Services = { connected.Select(l => l.Name) }, Offered = { (await links.OfferedAsync(context.CancellationToken)).Select(l => l.Name) },
        };
    }

    [OnlyReads("Who may look is never kept from them.")]
    public override async Task<UpdateCalendarResponse> UpdateCalendar(UpdateCalendarRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var sharing = (short)request.Sharing;
        if (sharing is < CalendarEntity.NotShared or > CalendarEntity.Full) throw RpcErrors.Invalid("sharing", "Choose how much of it to share.");
        // Someone else's doesn't exist.
        if (await MeAsync(context) is not { } me || !Guid.TryParse(request.Id, out var id)) throw RpcErrors.NotFound("Calendar");
        bool changed, fromWeb;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var held = await db.Calendars.AsNoTracking().Where(c => c.Id == id && c.PersonId == me && c.IsListed).ForUpdate().ToListAsync(ct);
            if (held is not [{ } calendar]) throw RpcErrors.NotFound("Calendar");
            (changed, fromWeb) = (calendar.Sharing != sharing, calendar.Address is not null);
            if (changed)
            {
                // Sharing more, what there was can stay until the rest has been read.
                if (sharing < calendar.Sharing) await db.CalendarEvents.Where(e => e.CalendarId == id).ExecuteDeleteAsync(ct);
                await db.Calendars.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Sharing, sharing).SetProperty(x => x.ReadAt, (DateTimeOffset?)null), ct);
                await transaction.CommitAsync(ct);
            }
        }

        // If it can't be just now, the next round does.
        if (changed && sharing != CalendarEntity.NotShared) await (fromWeb ? web.ReadSoonAsync(id, ct) : reader.ReadSoonAsync(me, ct, id));
        return new() { Calendar = ToContract(await db.Calendars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw RpcErrors.NotFound("Calendar")) };
    }

    public override async Task<CreateCalendarResponse> CreateCalendar(CreateCalendarRequest request, ServerCallContext context)
    {
        if ((short)request.Sharing is var sharing && sharing is < CalendarEntity.NotShared or > CalendarEntity.Full) throw RpcErrors.Invalid("sharing", "Choose how much of it to share.");
        var me = await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);
        return new() { Calendar = ToContract(await web.AddAsync(me.Id, request.Address, request.Name, sharing, context.CancellationToken)) };
    }

    public override async Task<DeleteCalendarResponse> DeleteCalendar(DeleteCalendarRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (await MeAsync(context) is not { } me || !Guid.TryParse(request.Id, out var id)) throw RpcErrors.NotFound("Calendar");
        // What was kept of it goes with it.
        if (await db.Calendars.Where(c => c.Id == id && c.PersonId == me && c.Address != null).ExecuteDeleteAsync(ct) == 1) return new();
        if (await db.Calendars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.PersonId == me && c.IsListed, ct) is { } theirs)
        {
            var from = ToContract(theirs).Service;
            throw RpcErrors.FailedPrecondition($"It's from {from}. Share nothing of it, or disconnect {from}.");
        }

        throw RpcErrors.NotFound("Calendar");
    }

    private Task<List<CalendarEntity>> MineAsync(Guid me, CancellationToken ct) => db.Calendars.AsNoTracking().Where(c => c.PersonId == me && c.IsListed).OrderByDescending(c => c.IsMain).ThenBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(ct);

    private async Task<Guid?> MeAsync(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User) is { } signIn
        ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(context.CancellationToken) : null;

    /// <summary>Shared in full and read as it is now, only something marked private has no title. Until it's been read again, nothing is said.</summary>
    internal static CalendarHidden Hidden(short sharing, DateTimeOffset? readAt, string? title) => title is not null ? CalendarHidden.Unspecified
        : sharing == CalendarEntity.Busy ? CalendarHidden.ByChoice
        : sharing == CalendarEntity.Full && readAt is not null ? CalendarHidden.Private : CalendarHidden.Unspecified;

    private static string? Of(CalendarEntity c) => c.Address is not null ? null : c.SourceId.StartsWith(ConnectionStore.GooglePrefix, StringComparison.Ordinal) ? ConnectionStore.Google : ConnectionStore.Microsoft365;

    private Contracts.Home.V1.Calendar ToContract(CalendarEntity c) => new() { Service = links.FirstOrDefault(l => l.Service == Of(c))?.Name ?? "", Id = c.Id.ToString(), Name = c.Name, Sharing = (CalendarSharing)c.Sharing, ReadTime = c.ReadAt?.ToTimestamp(), FromWeb = c.Address is not null, Problem = c.Problem ?? "" };

    private static DateTimeOffset Midnight(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    private static bool TryDay(string text, out DateOnly day) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day.Year is > 2000 and < 2200;
    private static string Say(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}
