using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Potager.Rules;

namespace Potager.Web;

/// <summary>
/// The garden without a connection: which pages a phone keeps besides those always kept (assets/worker.js), and forms sent later by Foyer's queue (js/offline.js),
/// which takes any page for a success unless its address has <c>error=</c>.
/// </summary>
internal static class Later
{
    public static bool Is(HttpContext http) => http.Request.Headers.ContainsKey("X-Foyer-Change");

    public static string Refused(string page, ApiValidationException why) => Refused(page, string.Join(' ', why.Fields.Values));
    public static string Refused(string page, string why) => $"{page}?error={Uri.EscapeDataString(why)}";

    /// <summary>The day something was pressed on a phone that sends it later; empty, for today, when it's sent at once. A phone whose clock is ahead means now.</summary>
    public static string Day(HttpContext http, string? at, GardenClock clock) =>
        Is(http) && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var pressed) && pressed < clock.Now ? Api.Rpc.Day(clock.DayOf(pressed)) : "";

    /// <summary>What's growing and the seed there is, each with a stamp that changes when its page would.</summary>
    public static async Task<IResult> KeepAsync(HttpContext http, PotagerClient api, GardenClock clock, BuildId build, CancellationToken ct)
    {
        var beds = await api.BedsAsync(ct);
        var everywhere = string.Join('\n', [build.Value, Api.Rpc.Day(clock.Today), clock.Zone.Id, http.Request.Cookies["foyer.theme"], .. PotagerPolicies.All.Where(p => http.User.May(p.Id)).Select(p => p.Id), .. beds.Select(b => b.Id + b.Name + b.AreaName)]);
        var (all, seeds, garden) = (await api.PlantingsAsync(ct: ct), await api.SeedsAsync(ct: ct), await api.GardenAsync(ct));
        // A packet's page has what was sown from it, and every plant to choose from.
        var (sown, plants) = (all.ToLookup(p => p.PacketId), string.Concat(seeds.Count == 0 ? [] : (await api.PlantsAsync(ct)).Select(p => p.Id + p.Name)));
        var saves = all.Where(p => p.FinishedOn.Length == 0).Select(p => new { url = "/potager/plantings/" + p.Id, stamp = Stamp(p.ToString()) })
            .Concat(seeds.Select(p => new { url = "/potager/seeds/" + p.Id, stamp = Stamp(p + plants + string.Concat(sown[p.Id])) }))
            // Each area's map, when there's more than one. The one last looked at is always kept.
            .Concat(garden.Areas.Where(_ => garden.Areas.Count > 1).Select(a => new { url = "/potager/garden/" + a.Id, stamp = Stamp(garden + string.Concat(all.Where(p => p.FinishedOn.Length > 0))) }));
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { saves });

        string Stamp(string page) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(everywhere + page)))[..16];
    }
}
