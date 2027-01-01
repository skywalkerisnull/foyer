using System.ComponentModel;
using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Assistants;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace Foyer.Host.Calendar;

/// <summary>"Around the house": what each part says is work about the home (<see cref="AroundHome"/>), put together by day. It knows no part, and one that's off or isn't answering only isn't in it.</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class AroundGrpcService(PartsGateway gateway, IPeople people, IZones zones, TimeProvider clock) : AroundService.AroundServiceBase
{
    /// <summary>How far back something may still be waiting, and how far on the garden's bin is looked for. With <see cref="MostDays"/> they're no more than a part is asked for.</summary>
    private const int Back = 30, Ahead = 16, MostDays = 14, Usual = 7;

    public override async Task<ListAroundHouseResponse> ListAroundHouse(ListAroundHouseRequest request, ServerCallContext context)
    {
        if (request.Days is < 0 or > MostDays) throw RpcErrors.Invalid("days", $"Give a number from 1 to {MostDays}.");
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime);
        var parts = await gateway.DatesAsync(today.AddDays(-Back), today.AddDays(MostDays + Ahead), user, ct);
        var (all, me) = (await people.AllAsync(ct), await people.MeAsync(user, ct));
        return new()
        {
            Today = Say(today), UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) },
            Entries = { Gather([.. parts.SelectMany(p => (p.Answer ?? []).Select(i => (p.Part.Id, i)))], today, request.Days == 0 ? Usual : request.Days, all, me?.Id, request.Mine) },
        };
    }

    /// <summary>What's late first, the oldest at the top; then by day, the bins before the rest and what has a time before what hasn't.</summary>
    internal static IReadOnlyList<AroundHouseEntry> Gather(IReadOnlyList<(string Part, DatedItem Item)> all, DateOnly today, int days, HomePeople people, Guid? me, bool mine)
    {
        var waste = all.Where(a => a.Item is { Around: { Kind: AroundKind.Bins, GardenWaste: true } } && a.Item.Day >= today).Select(a => a.Item.Day).Order().ToList();
        return
        [
            .. from a in all.Where(a => a.Item.Around is not null)
               let item = a.Item
               let around = item.Around!
               where item.Day < today.AddDays(days)
               // A truck that has been is nobody's work.
               where item.Day >= today || around.Kind != AroundKind.Bins
               where !mine || (me is not null && around.PersonId == me)
               orderby item.Day, around.Kind != AroundKind.Bins, item.Time is null, item.Time
               let whose = people.Find(around.PersonId)
               select new AroundHouseEntry
               {
                   Day = Say(item.Day), Start = Say(item.Time), End = Say(item.Until), Title = item.Title, Detail = item.Detail, Kind = (AroundHouseKind)around.Kind, Part = a.Part, Path = item.Path,
                   PersonId = whose?.Id.ToString() ?? "", PersonName = whose?.Name ?? "", IsMine = whose is not null && whose.Id == me, Booked = around.Booked, Late = item.Day < today, Bins = { Bins(item) },
                   GardenWasteOn = around is { Kind: not AroundKind.Bins, GardenWaste: true } && waste.FirstOrDefault(d => d >= item.Day) is var goes && goes != default ? Say(goes) : "",
               },
        ];
    }

    internal static IEnumerable<CalendarBin> Bins(DatedItem item) => (item.Around is { Kind: AroundKind.Bins } around ? around.Bins ?? [] : []).Select(b => new CalendarBin { Name = b.Name, Lid = b.Lid, Body = b.Body ?? "" });

    private static string Say(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Say(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
}

[McpServerToolType]
internal sealed class AroundTools(HomeClient api)
{
    [Rpc("ListAroundHouse")]
    [McpServerTool(Name = "around_the_house", Title = "Around the house", ReadOnly = true, OpenWorld = false)]
    [Description("Work about the home from every part this person can open, by day: bins, jobs about the house, visits that are booked, garden chores. What's late is first. 'gardenWasteOn' is when the garden's bin next goes, for what fills it. A part that isn't answering is named.")]
    public async Task<string> Around([Description("How many days from today, 14 at most.")] int days = 7, [Description("Only what's this person's own.")] bool mine = false, CancellationToken ct = default) => Json.Of(await api.AroundAsync(ct, days, mine));
}
