using System.Security.Claims;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Foyer.Host.Parts;

namespace Foyer.Host.Calendar;

/// <summary>What a page of the calendar is made from, for the whole of it and for one day.</summary>
internal sealed class CalendarDesk(HomeClient api, ShellData shell, IZones zones, IWeeks weeks, PartsStore parts, TimeProvider clock)
{
    /// <summary>An empty page for whoever is looking, by their clock: what's on is read once it's known which days.</summary>
    public async Task<(CalendarLook Look, DateTimeOffset At)> BeginAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (zone, at) = (await zones.OfAsync(user, ct), clock.GetUtcNow());
        var now = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        var today = DateOnly.FromDateTime(now);
        // Beside a sign-in there's only what it may do in the part whose page this is, and this is no part's.
        var may = await parts.PermissionsAsync(user, ct);
        return (new(CalendarViews.Month, today, today, now, await weeks.OfAsync(user, ct), false, zone, [])
        {
            Adds = [.. (await shell.AreasAsync()).Where(a => a.Answering).SelectMany(a => a.Info.OnADay ?? []).Where(a => a.Needs is null || may.Contains(a.Needs))],
        }, at);
    }

    /// <summary>The page with what's on over some days, and the parts that didn't answer.</summary>
    public async Task<(CalendarLook Look, IReadOnlyList<ModuleInfo> Gone, IReadOnlyList<CalendarBehind> Behind)> ReadAsync(CalendarLook look, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var areas = await shell.AreasAsync();
        var people = api.PeopleAsync(ct);
        var found = await api.CalendarEntriesAsync(CalendarLook.Key(first), CalendarLook.Key(last), ct);
        var colours = (await people).ToDictionary(p => p.Id, p => p.Colour);
        ModuleInfo? Part(string id) => areas.FirstOrDefault(a => a.Info.Id == id)?.Info;
        var bins = found.Entries.ToLookup(e => e.Bins.Count > 0);
        return (look with
        {
            Bins = [.. bins[true].Select(e => CalendarLook.Place(e, 0, look.Zone, Part(e.Part), 1))],
            On = [.. bins[false].Select((e, i) => CalendarLook.Place(e, i, look.Zone, Part(e.Part), colours.GetValueOrDefault(e.PersonId, 1)))],
            Unsure = found.UnreadDays.Select(d => CalendarLook.Read(d, look.Today)).OfType<DateOnly>().ToHashSet(),
        }, [.. found.UnavailableParts.Select(Part).OfType<ModuleInfo>()], found.Behind);
    }
}
