using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.Web;

/// <summary>
/// The garden without a connection: which pages a phone keeps besides those always kept (assets/worker.js), and forms sent later by Foyer's queue (js/offline.js),
/// which takes any page for a success unless its address has <c>error=</c>.
/// </summary>
internal static class Later
{
    public static bool Is(HttpContext http) => http.Request.Headers.ContainsKey("X-Foyer-Change");

    private const string Keep = "&keep=1";
    private static string Why(ApiValidationException why) => why.Fields.Count == 0 ? why.Message : string.Join(' ', why.Fields.Values);
    /// <summary>What needs something turned off since stays on the phone, until it's on again or whoever made it removes it (docs/adr/0012).</summary>
    public static string Refused(string page, ApiValidationException why) => Refused(page, Why(why)) + (why.Fields.Count == 0 ? Keep : "");
    /// <summary>One that stays on the phone, saying why, to be put right: nobody would know to record it again.</summary>
    public static string Kept(string page, ApiValidationException why) => Refused(page, Why(why)) + Keep;
    public static string Refused(string page, string why) => $"{page}?error={Uri.EscapeDataString(why)}";

    /// <summary>The day something was pressed on a phone that sends it later; empty, for today, when it's sent at once. A phone whose clock is ahead means now.</summary>
    public static string Day(HttpContext http, string? at, GardenClock clock) =>
        Is(http) && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var pressed) && pressed < clock.Now ? Api.Rpc.Day(clock.DayOf(pressed)) : "";

    /// <summary>The moment, for what has one. Empty is now, as <see cref="Day"/> has it.</summary>
    public static string Moment(HttpContext http, string? at, GardenClock clock) =>
        Is(http) && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var pressed) && pressed < clock.Now ? pressed.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : "";

    /// <summary>The beds, what's growing and the seed there is, each with a stamp that changes when its page would.</summary>
    public static async Task<IResult> KeepAsync(HttpContext http, PotagerClient api, GardenClock clock, BuildId build, IFeatures features, CancellationToken ct)
    {
        var garden = await api.GardenAsync(ct);
        var beds = garden.Beds;
        var everywhere = string.Join('\n', [build.Value, Api.Rpc.Day(clock.Today), clock.Zone.Id, HouseSettings.LookOf(http.RequestServices.GetRequiredService<ISettings>(), http), .. Switches.All.Where(f => features.On(f.Id)).Select(f => f.Id), .. PotagerPolicies.All.Where(p => http.User.May(p.Id)).Select(p => p.Id), .. beds.Select(b => b.Id + b.Name + b.AreaName)]);
        var (all, seeds) = (await api.PlantingsAsync(ct: ct), features.On(Switches.Seeds) ? await api.SeedsAsync(ct: ct) : []);
        // A planting's page has every bed's clear spaces.
        var spaces = string.Concat(beds.Select(b => { var its = b.Clone(); its.Water = null; its.Marks.Clear(); return its; })) + string.Concat(garden.Supports);
        var ours = (await api.ChoresAsync(ct: ct)).Chores;
        var chores = string.Concat(ours);
        // A fresh forecast isn't a new page while it says the same.
        foreach (var water in beds.Select(b => b.Water).OfType<Water>().Where(w => !w.WeatherStale)) water.WeatherAsOf = "";
        // A packet's page has what was sown from it, and every plant to choose from.
        var (sown, plants) = (all.ToLookup(p => p.PacketId), string.Concat(seeds.Count == 0 ? [] : (await api.PlantsAsync(ct)).Select(p => p.Id + p.Name)));
        var saves = all.Where(p => p.FinishedOn.Length == 0).Select(p => new { url = "/potager/plantings/" + p.Id, stamp = Stamp(p + spaces) })
            .Concat(seeds.Select(p => new { url = "/potager/seeds/" + p.Id, stamp = Stamp(p + plants + string.Concat(sown[p.Id])) }))
            .Concat(beds.Select(b => new { url = "/potager/beds/" + b.Id, stamp = Stamp($"{b}{garden.Areas}{string.Concat(garden.Supports.Where(s => s.BedId == b.Id))}{string.Concat(all.Where(p => p.BedId == b.Id && p.FinishedOn.Length > 0))}") }))
            .Concat(garden.Supports.Select(s => new { url = "/potager/supports/" + s.Id, stamp = Stamp(s + spaces + garden.Areas) }))
            .Concat((await api.GroundsAsync(ct)).Select(g => new { url = "/potager/grounds/" + g.Id, stamp = Stamp(g + chores + garden) }))
            .Concat(ours.Select(c => new { url = "/potager/chores/" + c.Id, stamp = Stamp(c.ToString()) }))
            // Each area's map, when there's more than one. The one last looked at is always kept.
            .Concat(garden.Areas.Where(_ => garden.Areas.Count > 1 && features.On(Switches.Map)).Select(a => new { url = "/potager/garden/" + a.Id, stamp = Stamp(garden + string.Concat(all.Where(p => p.FinishedOn.Length > 0))) }));
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { saves });

        string Stamp(string page) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(everywhere + page)))[..16];
    }
}
