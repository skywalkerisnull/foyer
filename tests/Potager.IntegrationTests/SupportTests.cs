using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;

namespace Potager.IntegrationTests;

/// <summary>What there is to climb, where it is, what it shades, and the wind that could bring it down.</summary>
public sealed class SupportTests(Services services)
{
    private const string Supports = "/potager/v1/supports";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>A garden 9 by 6 metres, with a bed 2.4 by 1.2 in the middle of it.</summary>
    private async Task<(Arrangement Foyer, HttpClient Api, string Area, string Bed)> StartAsync(int north = 0, double? gust = null)
    {
        var foyer = await Garden.StartAsync(services, false, ["potager"]);
        var api = await foyer.ApiAsync("parent");
        if (gust is { } g)
        {
            foyer.Weather.Gust = g;
            (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
            for (var i = 0; i < 150 && ((string?)(await api.ReadAsync("/potager/v1/garden"))["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        }

        var area = await api.AreaAsync(north: north);
        return (foyer, api, area, await api.BedAsync(also: new { name = "Back fence", shape = "BED_SHAPE_RECTANGLE", widthCm = 240, lengthCm = 120, placement = new { areaId = area, xCm = 300, yCm = 300 } }));
    }

    private static async Task<JsonNode> OneAsync(HttpClient api, string id) => (await api.ReadAsync(Supports)).All("supports").Single(s => (string)s!["id"]! == id)!;
    private static (int, int, int, int) Ends(JsonNode s) => ((int?)s["x1Cm"] ?? 0, (int?)s["y1Cm"] ?? 0, (int?)s["x2Cm"] ?? 0, (int?)s["y2Cm"] ?? 0);
    private static Task<JsonNode> TrellisAsync(HttpClient api, string bed, string along = "EDGE_NORTH", string kind = "SUPPORT_KIND_TRELLIS", int height = 180) => api.AddAsync(Supports, new { kind, bedId = bed, along, heightCm = height });
    private static async Task<JsonNode> PlantingAsync(HttpClient api, string id) => (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == id)!;
    private static string[] Warnings(JsonNode planting) => [.. planting.All("warnings").Select(w => (string)w!)];

    [Fact]
    public async Task A_support_on_a_bed_moves_and_turns_with_it()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var trellis = await TrellisAsync(api, bed);
        Assert.Equal((180, 240, 420, 240), Ends(trellis));
        Assert.Equal(("Trellis on the north edge of Back fence", 240), ((string)trellis["called"]!, (int)trellis["lengthCm"]!));
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { placement = new { xCm = 400, yCm = 300, turnDeg = 90 } });
        var now = await OneAsync(api, (string)trellis["id"]!);
        Assert.Equal((460, 180, 460, 420), Ends(now));
        Assert.Equal("Trellis on the east edge of Back fence", (string)now["called"]!);

        // An update that doesn't say which edge leaves it there; an old one is refused.
        now["along"] = "EDGE_UNSPECIFIED";
        now["heightCm"] = 200;
        var one = $"{Supports}/{(string)now["id"]!}";
        (await api.PutAsJsonAsync(one, now, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(("EDGE_EAST", 200), ((string)(await OneAsync(api, (string)now["id"]!))["along"]!, (int)(await OneAsync(api, (string)now["id"]!))["heightCm"]!));
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync(one, now, Ct)).RefusedAsync());
        // It goes with its bed.
        (await api.DeleteAsync("/potager/v1/beds/" + bed, Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await api.ReadAsync(Supports)).All("supports"));
    }

    [Fact]
    public async Task Along_the_north_edge_follows_the_gardens_north()
    {
        var (foyer, api, area, bed) = await StartAsync(north: 90);
        await using var _1 = foyer;
        using var _2 = api;
        // East is up, so north is to the left.
        var trellis = await TrellisAsync(api, bed);
        var (x1, _, x2, _) = Ends(trellis);
        Assert.Equal((180, 180), (x1, x2));
        (await api.PutAsJsonAsync("/potager/v1/areas/" + area, new { name = "Garden", widthCm = 900, lengthCm = 600, northDeg = 0 }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("EDGE_WEST", (string)(await OneAsync(api, (string)trellis["id"]!))["along"]!);
    }

    [Fact]
    public async Task Where_it_can_go_is_checked()
    {
        var (foyer, api, area, _) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        async Task<string[]> RefusedAsync(object support) => await (await api.PostAsJsonAsync(Supports, support, Ct)).RefusedAsync();
        var off = await api.BedAsync("Not drawn");
        var pot = await api.BedAsync(also: new { name = "Pot", kind = "BED_KIND_POT", shape = "BED_SHAPE_ROUND", widthCm = 40, lengthCm = 40, placement = new { areaId = area, xCm = 700, yCm = 300 } });
        Assert.Equal(["along"], await RefusedAsync(new { kind = 1, bedId = off, along = "EDGE_NORTH", heightCm = 100 }));
        Assert.Equal(["along"], await RefusedAsync(new { kind = 1, bedId = pot, along = "EDGE_NORTH", heightCm = 100 }));
        Assert.Equal(["kind", "height_cm", "x2_cm"], await RefusedAsync(new { x1Cm = 10, y1Cm = 10, x2Cm = 901, y2Cm = 10 }));
        Assert.Equal((700, 300, 700, 300), Ends(await TrellisAsync(api, pot, "EDGE_MIDDLE", "SUPPORT_KIND_STAKES")));
        Assert.Equal("Trellis in the middle of Not drawn", (string)(await TrellisAsync(api, off, "EDGE_MIDDLE"))["called"]!);

        // One by itself stands in its area's way of being made smaller, or removed.
        await api.AddAsync(Supports, new { kind = "SUPPORT_KIND_FENCE", x1Cm = 100, y1Cm = 590, x2Cm = 850, y2Cm = 590, heightCm = 150 });
        Assert.Equal(["width_cm"], await (await api.PutAsJsonAsync("/potager/v1/areas/" + area, new { name = "Garden", widthCm = 800, lengthCm = 600 }, Ct)).RefusedAsync());
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Supports, new { kind = 1, bedId = pot, along = 5, heightCm = 100 }, Ct)).StatusCode);
        Assert.Equal(3, (await child.ReadAsync(Supports)).All("supports").Count);
    }

    [Fact]
    public async Task A_climber_is_offered_supports_and_an_ordinary_plant_isnt()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var trellis = (string)(await TrellisAsync(api, bed))["id"]!;
        using var alex = await foyer.SignInAsync("alex");
        async Task<string> NewAsync(string plant) => await alex.GetStringAsync($"/potager/plantings/new?bed={bed}&plant={await api.PlantAsync(plant)}", Ct);
        Assert.Contains($"value=\"{trellis}\" selected", await NewAsync("Beans"), StringComparison.Ordinal);
        Assert.DoesNotContain("What it climbs", await NewAsync("Lettuce"), StringComparison.Ordinal);
        Assert.Contains("What it climbs", await alex.GetStringAsync("/potager/plantings/new", Ct), StringComparison.Ordinal);

        // It suits a bed with something free to climb, and only that one.
        await api.AddAsync("/potager/v1/plants", new { name = "Hops", chosen = true, climbs = true, sowFrom = 1, sowTo = 12, start = "START_DIRECT" });
        var bare = await api.BedAsync("Bare");
        string[] Suit(JsonNode guide, string its) => [.. guide.All("suits").Where(s => (string)s!["bedId"]! == its).SelectMany(s => s!.All("plantNames")).Select(n => (string)n!)];
        var guide = await api.ReadAsync("/potager/v1/planting-guide");
        Assert.Contains("Hops", Suit(guide, bed));
        Assert.DoesNotContain("Hops", Suit(guide, bare));
        await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis });
        Assert.DoesNotContain("Hops", Suit(await api.ReadAsync("/potager/v1/planting-guide"), bed));
        // Its page, the bed's and the search have it.
        Assert.Contains("Beans", await alex.GetStringAsync("/potager/supports/" + trellis, Ct), StringComparison.Ordinal);
        Assert.Contains("Trellis on the north edge", await alex.GetStringAsync("/potager/beds/" + bed, Ct), StringComparison.Ordinal);
        Assert.Contains("data-support=\"" + trellis, await alex.GetStringAsync("/potager/garden", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_removed_support_leaves_its_plantings_with_nothing_to_climb()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var trellis = (string)(await TrellisAsync(api, bed))["id"]!;
        var beans = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis });
        var id = (string)beans["id"]!;
        Assert.Equal(("Trellis on the north edge of Back fence", false), ((string)beans["supportName"]!, (bool?)beans["needsSupport"] ?? false));
        // A change that says nothing of it leaves it, and so does a phone's page from before there were any.
        beans.AsObject().Remove("supportId");
        beans["note"] = "Doing well";
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + id, beans, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(trellis, (string)(await PlantingAsync(api, id))["supportId"]!);

        (await api.DeleteAsync($"{Supports}/{trellis}", Ct)).EnsureSuccessStatusCode();
        var left = await PlantingAsync(api, id);
        Assert.True((bool)left["needsSupport"]!);
        Assert.Contains("It climbs, and has nothing to climb yet.", Warnings(left));
        // Seedlings in a tray have a while yet, and lettuce never needs any.
        foreach (var (plant, start) in new[] { ("Tomatoes", "START_TRAY"), ("Lettuce", "START_DIRECT") })
            Assert.False((bool?)(await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync(plant), bedId = bed, start }))["needsSupport"] ?? false);
    }

    [Fact, Setting("potager.shade_day")]
    public async Task What_it_shades_is_drawn_and_said()
    {
        var (foyer, api, _, bed) = await StartAsync(gust: 20);
        await using var _1 = foyer;
        using var _2 = api;
        var trellis = (string)(await TrellisAsync(api, bed, height: 200))["id"]!;
        // Bare, it shades nothing.
        Assert.Empty((await api.ReadAsync("/potager/v1/garden?shade=SHADE_DAY_MIDWINTER")).All("shadows"));
        await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis, patch = new { xCm = 0, yCm = 0, widthCm = 240, lengthCm = 20 } });
        // It's in all year, so for its winter too.
        var beetroot = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beetroot"), bedId = bed, readyOn = Garden.Day(360), patch = new { xCm = 0, yCm = 40, widthCm = 240, lengthCm = 40 } });
        Assert.Contains("The trellis on the north edge of Back fence may shade it at midday.", Warnings(beetroot));
        Assert.Contains(Warnings((await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["plantName"]! == "Beans")!), w => w == "Up there it may shade the beetroot at midday.");

        // 53.5 degrees from overhead: 1.35 for each centimetre up, straight down a map with north at its top.
        var shadow = (await api.ReadAsync("/potager/v1/garden?shade=SHADE_DAY_MIDWINTER")).All("shadows").Single()!;
        Assert.InRange((int)shadow["downCm"]!, 268, 272);
        Assert.Equal(0, (int?)shadow["acrossCm"] ?? 0);
        (await api.PutAsJsonAsync("/v1/settings/potager.shade_day", new { value = "midwinter" }, Ct)).EnsureSuccessStatusCode();
        var garden = await api.ReadAsync("/potager/v1/garden");
        for (var i = 0; i < 100 && (string)garden["shade"]! != "SHADE_DAY_MIDWINTER"; i++) { await Task.Delay(100, Ct); garden = await api.ReadAsync("/potager/v1/garden"); }
        Assert.Equal(shadow.ToJsonString(), garden.All("shadows").Single()!.ToJsonString());
        Assert.Empty((await api.ReadAsync("/potager/v1/garden?shade=SHADE_DAY_OFF")).All("shadows"));
    }

    [Fact]
    public async Task Without_a_place_nothing_is_said()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        await TrellisAsync(api, bed, kind: "SUPPORT_KIND_WALL", height: 300);
        var beetroot = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beetroot"), bedId = bed, readyOn = Garden.Day(360), patch = new { xCm = 0, yCm = 0, widthCm = 240, lengthCm = 40 } });
        Assert.Empty(Warnings(beetroot));
        Assert.Empty((await api.ReadAsync("/potager/v1/garden?shade=SHADE_DAY_MIDWINTER")).All("shadows"));
    }

    [Fact]
    public async Task Strong_wind_is_said_only_with_a_climber_up()
    {
        var (foyer, api, _, bed) = await StartAsync(gust: 72);
        await using var _1 = foyer;
        using var _2 = api;
        var trellis = (string)(await TrellisAsync(api, bed))["id"]!;
        Assert.Empty((await api.ReadAsync("/potager/v1/garden")).All("notes"));
        await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis });
        var note = (string)(await api.ReadAsync("/potager/v1/garden")).All("notes").Single()!;
        Assert.StartsWith("Strong wind ", note, StringComparison.Ordinal);
        Assert.EndsWith("(gusts to 72 km/h): check ties and stakes.", note, StringComparison.Ordinal);
        Assert.Equal(note, (string)(await api.ReadAsync("/potager/v1/jobs"))["wind"]!);
        // The garden on another day has nothing of today's wind.
        Assert.Empty((await api.ReadAsync("/potager/v1/garden?on=" + Garden.Day(-3))).All("notes"));
    }
}
