using System.Security.Claims;
using Foyer;

namespace Tablinum.Web;

/// <summary>What Tablinum would like settled while Foyer is being set up (Foyer's ADR-0026).</summary>
internal sealed class HouseSetup(TablinumClient api, BinClient bins) : ISetup
{
    public string Module => TablinumModule.Id;

    public async Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (things, trades) = (user.May(TablinumPermissions.Things), user.May(TablinumPermissions.Upkeep));
        if (!things && !trades) return [];
        var (kept, known, collected) = (api.ThingsAsync(ct), api.TradesAsync(ct), bins.BinsAsync(ct));
        var all = Steps((await kept).Count, (await known).Count, (await collected).Count);
        return [.. all.Where(s => s.Id == Things ? things : trades)];
    }

    private const string Things = "tablinum.things", Trades = "tablinum.trades", Bins = "tablinum.bins";

    /// <summary>The steps, from what's there. Pure.</summary>
    public static IReadOnlyList<SetupStep> Steps(int things, int trades, int bins) =>
    [
        new(Things, "The first thing in the house", things == 0 ? "The fridge, say, with its warranty and its manual" : things == 1 ? "1 is here" : $"{things} are here", "/tablinum/things/new", things > 0),
        new(Bins, "Which bins go out, and when", bins == 0 ? "So they’re on the calendar, with a nudge the evening before" : bins == 1 ? "1 is here" : $"{bins} are here", bins == 0 ? "/tablinum/bins/setup" : "/tablinum/bins", bins > 0),
        new(Trades, "Who you call", trades == 0 ? "A plumber or an electrician you’d have back" : trades == 1 ? "1 is here" : $"{trades} are here", "/tablinum/trades/new", trades > 0, IfYouLike: true),
    ];
}
