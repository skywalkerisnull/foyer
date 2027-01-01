using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Tablinum.Infrastructure;

namespace Tablinum.Web;

/// <summary>
/// Upkeep without a connection: the jobs a phone keeps (assets/worker.js), so a round can be walked with no signal, and what's pressed then, sent later by Foyer's queue (js/offline.js), which takes any
/// page for a success unless its address has <c>error=</c>.
/// </summary>
internal static class Later
{
    public static bool Is(HttpContext http) => http.Request.Headers.ContainsKey("X-Foyer-Change");

    public static string Refused(string page, ApiValidationException why) => $"{page}?error={Uri.EscapeDataString(why.Fields.Count == 0 ? why.Message : string.Join(' ', why.Fields.Values))}{(Is(why) ? "&keep=1" : "")}";
    // What needs something turned off since stays on the phone, until it's on again or whoever made it removes it (docs/adr/0012).
    private static bool Is(ApiValidationException why) => why.Fields.Count == 0;

    /// <summary>The day something was pressed on a phone that sends it later; empty, for today, when it's sent at once. A phone whose clock is ahead means now.</summary>
    public static string Day(HttpContext http, HomeClock clock) =>
        Is(http) && long.TryParse(http.Request.Headers["X-Foyer-Made"], CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms < clock.Now.ToUnixTimeMilliseconds() ? clock.DayOf(DateTimeOffset.FromUnixTimeMilliseconds(ms)).Iso() : "";

    /// <summary>The jobs there are, each with a stamp that changes when its page would.</summary>
    public static async Task<IResult> KeepAsync(HttpContext http, TablinumClient api, HomeClock clock, BuildId build, ISettings settings, CancellationToken ct)
    {
        var everywhere = string.Join('\n', [build.Value, clock.Today.Iso(), HouseSettings.LookOf(settings, http), .. TablinumPermissions.All.Where(p => http.User.May(p.Id)).Select(p => p.Id)]);
        var (jobs, things, work, people, trades, consumables) = (await api.JobsAsync(ct, all: true), await api.ThingsAsync(ct), (await api.WorkAsync(ct, limit: 200)).ToLookup(w => w.JobId), await api.PeopleAsync(ct), await api.TradesAsync(ct), await api.ConsumablesAsync(ct));
        // Every job's page has who could have done it, and what it could use.
        everywhere += string.Concat(people) + string.Concat(trades) + string.Concat(consumables);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new
        {
            saves = jobs.Where(j => !j.IsOver).Select(j => new { url = "/tablinum/upkeep/" + j.Id, stamp = Stamp($"{j}{string.Concat(things.Where(t => t.Id == j.ThingId))}{string.Concat(work[j.Id])}") }),
        });

        string Stamp(string page) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(everywhere + page)))[..16];
    }
}
