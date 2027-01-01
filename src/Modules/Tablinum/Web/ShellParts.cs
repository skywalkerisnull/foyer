using System.Security.Claims;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Infrastructure;
using Tablinum.Upkeep;

namespace Tablinum.Web;

/// <summary>What Tablinum adds to "Needs a look": jobs due, warranties about to end, and what to buy, for those who'd do something about it.</summary>
internal sealed class HouseAttention(TablinumClient api, BinParts bins) : IAttention
{
    public string Module => TablinumModule.Id;

    [Rpc("GetOverview", "ListBinDays")]
    public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (now, binsOut) = (api.OverviewAsync(ct), bins.AttentionAsync(user, ct));
        return [.. await binsOut, .. For(await now, user.May(TablinumPermissions.Things), user.May(TablinumPermissions.Upkeep))];
    }

    internal static IReadOnlyList<AttentionItem> For(GetOverviewResponse now, bool keepsThings, bool setsUpkeep)
    {
        var today = Text.Date(now.Today)!.Value;
        var items = now.Due.Select(j => j.Booking is { } b
            // Once its day has gone, whether it was done is for somebody to say. It isn't late.
            ? new AttentionItem(Text.Date(b.On) < today ? $"{j.Name}: did it happen?" : j.Name, $"{Text.For(j)}. {Text.When(j, today)}{(b.TradeName.Length > 0 ? $", {b.TradeName}" : "")}", $"/tablinum/upkeep/{j.Id}", "Look", $"{b.On} booked{(Text.Date(b.On) < today ? " past" : "")}", Reminders.About(j.Id))
            : new AttentionItem(j.Name, $"{Text.For(j)}. {(j.NextDue == now.Today ? j.Schedule?.Once is null ? $"{Text.Often(j.Schedule)}. {Text.LastDone(j.LastDone, today)}" : "Today" : Text.Due(j.NextDue, today))}", $"/tablinum/upkeep/{j.Id}", "How", AttentionItem.When(Text.Date(j.NextDue)!.Value, today), Reminders.About(j.Id))).ToList();
        // The title is part of which one it is (AttentionItem.Occasion), so "tomorrow" goes in the detail.
        if (keepsThings) items.AddRange(now.WarrantiesEnding.Select(w => new AttentionItem($"{w.ThingName}: warranty ends {Text.PlainDay(w.Until)}",
            Text.Day(w.Until, today) is ("today" or "tomorrow") and var soon ? $"That's {soon}. Anything not right with it is best raised before then" : "Anything not right with it is best raised before then", $"/tablinum/things/{w.ThingId}", Occasion: w.Until)));
        if (setsUpkeep && now.ToBuy.Count > 0)
        {
            var first = now.ToBuy[0];
            var (day, next) = (Text.Date(first.NeededBy) is { } by ? $", {Text.Day(by, today)}" : "", now.ToBuy.Count);
            var which = string.Join(' ', now.ToBuy.Select(b => $"{b.ConsumableId}×{b.ShortBy}@{b.NeededBy}"));
            items.Add(next == 1
                ? new AttentionItem($"Buy {first.ShortBy} × {Text.InSentence(Text.Sized(first.Name, first.Size))}", $"{first.NeededFor}{day}", "/tablinum/consumables", Occasion: which)
                : new AttentionItem($"{next} things to buy for upkeep", $"The first for {Text.InSentence(first.NeededFor)}{day}", "/tablinum/consumables", Occasion: which));
        }

        return items;
    }
}

/// <summary>Jobs on the day they're booked for or else due, and the last day of a warranty for those who keep the things. A job's later turns aren't there: when they fall depends on when it's done.</summary>
internal sealed class HouseDates(TablinumClient api, BinParts bins) : IDates
{
    public string Module => TablinumModule.Id;

    [Rpc("ListJobs", "ListThings", "ListBinDays")]
    public async Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct)
    {
        var jobs = api.JobsAsync(ct, from: first.Iso(), to: last.Iso());
        var things = user.May(TablinumPermissions.Things) ? api.ThingsAsync(ct) : Task.FromResult<IReadOnlyList<Contracts.Things.V1.Thing>>([]);
        var binDays = bins.DatesAsync(first, last, ct);
        await Task.WhenAll(jobs, things, binDays);
        return
        [
            .. await binDays,
            .. (await jobs).Select(j => new DatedItem(Text.On(j)!.Value, Text.Time(j.Booking?.From), j.Booking is null ? j.Name : $"{j.Name}, booked", string.Join(", ", new[] { j.Booking is null ? "Due" : j.Booking.TradeName, Text.For(j), j.PersonName }.Where(s => s.Length > 0)), $"/tablinum/upkeep/{j.Id}",
                Until: Text.Time(j.Booking?.Until), Around: new(AroundKind.Job, Guid.TryParse(j.PersonId, out var whose) ? whose : null, j.Booking is not null))),
            .. from t in await things
               where Text.Date(t.WarrantyUntil) is { } until && until >= first && until <= last
               select new DatedItem(Text.Date(t.WarrantyUntil)!.Value, null, $"{t.Name}: warranty ends", "", $"/tablinum/things/{t.Id}"),
        ];
    }
}

/// <summary>
/// Things, papers, jobs and trades, from Foyer's search. There are at most a few hundred, so it looks through what the API lists: what
/// someone searches for is then never in an address.
/// </summary>
internal sealed class HouseSearch(TablinumClient api, BinParts bins, Infrastructure.HomeClock clock, ISettings settings) : ISearch
{
    public string Module => TablinumModule.Id;

    [Rpc("ListThings", "ListPapers", "ListJobs", "ListTrades", "ListRooms", "ListBins")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct)
    {
        var asked = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Has(params string[] texts) => asked.All(w => texts.Any(t => t.Contains(w, StringComparison.OrdinalIgnoreCase)));
        var (things, papers, jobs, trades, rooms) = (api.ThingsAsync(ct), api.PapersAsync(ct), api.JobsAsync(ct, all: true), api.TradesAsync(ct), user.May(TablinumPermissions.Done) ? api.RoomsAsync(ct) : Task.FromResult<IReadOnlyList<Room>>([]));
        var inBins = bins.FindAsync(Has, ct);
        await Task.WhenAll(things, papers, jobs, trades, rooms, inBins);
        var today = clock.Today;
        return
        [
            .. (await things).Where(t => Has(t.Name, t.Place, t.Make, t.Model, t.Serial, t.Notes)).Select(t => new SearchHit(t.Name, t.Place.Length > 0 ? t.Place : "Thing", $"/tablinum/things/{t.Id}"))
                .Concat(await inBins)
                .Concat((await jobs).Where(j => Has(j.Name, j.ThingName, j.Place, j.Booking?.TradeName ?? "", j.ThingId.Length + j.Place.Length == 0 ? Text.WholeHouse : "")).Select(j => new SearchHit(j.Name, $"{Text.For(j)}. {Text.When(j, today)}", $"/tablinum/upkeep/{j.Id}")))
                .Concat((await rooms).Where(r => r.BatteryCount > 0 && Has("Low battery", "Flat battery", r.Name, r.ThingName)).Select(r => new SearchHit($"Low battery: {r.Name}", r.ThingName, $"/tablinum/low#r-{r.Id}")))
                .Concat((await papers).Where(p => Has(p.Name, p.ThingName, p.WorkWhat, Text.Of(p.Kind))).Select(p => new SearchHit(p.Name, $"{Text.Of(p.Kind)}, {(p.ThingName.Length > 0 ? p.ThingName : p.WorkWhat.Length > 0 ? p.WorkWhat : "the house")}", p.JobId.Length > 0 ? $"/tablinum/upkeep/{p.JobId}" : p.ThingId.Length > 0 ? $"/tablinum/things/{p.ThingId}" : "/tablinum/papers")))
                .Concat((await trades).Where(t => Has(t.Name, t.Does)).Select(t => new SearchHit(t.Name, t.Does.Length > 0 ? t.Does : "Trade", "/tablinum/trades")))
                .Take(settings.Get(TablinumSettings.SearchShows)),
        ];
    }
}
