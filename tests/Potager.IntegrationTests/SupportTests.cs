using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>What there is to climb, where it is, what it shades, and the wind that could bring it down.</summary>
public sealed partial class SupportTests(Services services)
{
    private const string Supports = "/potager/v1/supports";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")] private static partial Regex Token();
    [GeneratedRegex("name=\"_handler\" value=\"support\"")] private static partial Regex Handler();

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

        // Made round, it has only a middle.
        async Task ShapeAsync(string shape) => await api.AddAsync($"/potager/v1/beds/{bed}:place", new { shape, widthCm = 240, lengthCm = 120, placement = new { xCm = 400, yCm = 300, turnDeg = 90 } });
        await ShapeAsync("BED_SHAPE_ROUND");
        Assert.Equal(("Trellis in the middle of Back fence", "EDGE_MIDDLE"), ((string)(await OneAsync(api, (string)now["id"]!))["called"]!, (string)(await OneAsync(api, (string)now["id"]!))["along"]!));
        await ShapeAsync("BED_SHAPE_RECTANGLE");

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
        Assert.Contains($"value=\"{trellis}\" selected", await NewAsync("Cucumbers"), StringComparison.Ordinal);
        var page = await NewAsync("Lettuce");
        Assert.DoesNotContain($"value=\"{trellis}\" selected", page, StringComparison.Ordinal);
        // Which are asked about, and which aren't offered any: the page's styles go by these.
        foreach (var (plant, climbs) in new[] { ("Cucumbers", "yes"), ("Beans", "ask"), ("Lettuce", "no") }) Assert.Matches($"value=\"{await api.PlantAsync(plant)}\"[^>]*data-climbs=\"{climbs}\"", page);

        // It's suggested for either bed, and one with nothing free to climb says so.
        await api.AddAsync("/potager/v1/plants", new { name = "Hops", chosen = true, climbs = true, sowFrom = 1, sowTo = 12, start = "START_DIRECT" });
        var bare = await api.BedAsync("Bare");
        string[] Suit(JsonNode guide, string its, string which = "plantNames") => [.. guide.All("suits").Where(s => (string)s!["bedId"]! == its).SelectMany(s => s!.All(which)).Select(n => (string)n!)];
        var guide = await api.ReadAsync("/potager/v1/planting-guide");
        Assert.Contains("Hops", Suit(guide, bed));
        Assert.DoesNotContain("Hops", Suit(guide, bed, "needSupport"));
        Assert.Contains("Hops", Suit(guide, bare));
        Assert.Contains("Hops", Suit(guide, bare, "needSupport"));
        Assert.Contains("hops (needs something to climb)", await alex.GetStringAsync("/potager/plants", Ct), StringComparison.Ordinal);
        await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis });
        Assert.Contains("Hops", Suit(await api.ReadAsync("/potager/v1/planting-guide"), bed, "needSupport"));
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
        var beans = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis, climbs = true });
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
        // Said where the garden is listed too.
        Assert.True((bool)(await api.ReadAsync("/potager/v1/garden")).All("beds").Single(b => (string)b!["id"]! == bed)!["growing"]!.AsArray().Single(g => (string)g!["plantingId"]! == id)!["needsSupport"]!);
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
        // Only just sown, they shade nothing today. An earlier day's page still offers whose shade to see.
        Assert.Empty((await api.ReadAsync("/potager/v1/garden?shade=SHADE_DAY_TODAY")).All("shadows"));
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Shade at midday, on the map", await alex.GetStringAsync("/potager/garden?on=" + Garden.Day(-3), Ct), StringComparison.Ordinal);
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

    [Fact]
    public async Task Beans_are_asked_about_and_the_answer_is_kept()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        async Task<JsonNode> BeansAsync() => (await api.ReadAsync("/potager/v1/plants")).All("plants").First(p => (string)p!["name"]! == "Beans")!;
        async Task<JsonNode> PlantAsync(bool? climbs) => await api.AddAsync("/potager/v1/plantings", climbs is { } does ? new { plantId = await api.PlantAsync("Beans"), bedId = bed, climbs = does } : new { plantId = await api.PlantAsync("Beans"), bedId = bed });
        var before = await BeansAsync();
        Assert.Null(before["climbs"]);
        Assert.False((bool?)(await PlantAsync(null))["needsSupport"] ?? false);
        Assert.Null((await BeansAsync())["climbs"]);
        Assert.True((bool)(await PlantAsync(true))["needsSupport"]!);
        // The first to say it is kept.
        await PlantAsync(false);
        var now = await BeansAsync();
        Assert.True((bool)now["climbs"]!);
        // A plant's page open meanwhile is out of date.
        var one = "/potager/v1/plants/" + now["id"];
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync(one, before, Ct)).RefusedAsync());

        // From a page opened before there were any, nothing is said of either, and they stay.
        now["heightCm"] = 220;
        now = (await (await api.PutAsJsonAsync(one, now, Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        now.AsObject().Remove("climbs");
        now.AsObject().Remove("heightCm");
        (await api.PutAsJsonAsync(one, now, Ct)).EnsureSuccessStatusCode();
        now = await BeansAsync();
        Assert.Equal((true, 220), ((bool)now["climbs"]!, (int)now["heightCm"]!));
    }

    [Fact]
    public async Task A_new_garden_knows_what_climbs_and_asks_of_beans()
    {
        var (foyer, api, _, _) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var plants = (await api.ReadAsync("/potager/v1/plants")).All("plants");
        Assert.Equal(["Cucumbers", "Snow peas", "Tomatoes"], plants.Where(p => (bool?)p!["climbs"] == true).Select(p => (string)p!["name"]!).Order());
        Assert.Equal(["Beans"], plants.Where(p => p!["climbs"] is null).Select(p => (string)p!["name"]!));
        Assert.Equal(180, (int)plants.First(p => (string)p!["name"]! == "Tomatoes")!["heightCm"]!);
    }

    [Fact]
    public async Task In_a_garden_in_use_nothing_is_said_of_whats_growing_and_the_next_is_asked_about()
    {
        var database = await services.NewDatabaseAsync();
        await using (var home = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options)) await home.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        await using (var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(m => m.EndsWith("_Figures", StringComparison.Ordinal)), Ct);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO potager.beds (id, name, name_key, kind, size, sun, note, added_on, updated_at) VALUES ('0190a000-0000-7000-8000-000000000001', 'Back', 'back', 1, '', 0, '', current_date, now());
                UPDATE potager.plants SET name = 'Bush beans', name_key = 'bush beans' WHERE key = 'beans';
                UPDATE potager.plants SET name = 'Climbing spinach', name_key = 'climbing spinach' WHERE key = 'silverbeet';
                INSERT INTO potager.plantings (id, plant_id, bed_id, started_on, start, outcome, note, variety, came_up, layout, updated_at)
                    SELECT gen_random_uuid(), id, '0190a000-0000-7000-8000-000000000001', current_date - 40, 1, 0, '', '', 0, 0, now() FROM potager.plants WHERE key IN ('beans', 'cucumbers');
                """, Ct);
        }

        await using var foyer = await Arrangement.StartOnAsync(database, services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], Arrangement.NoRounds);
        using var api = await foyer.ApiAsync("parent");
        var plants = (await api.ReadAsync("/potager/v1/plants")).All("plants");
        Assert.Equal(["Bush beans", "Climbing spinach", "Cucumbers", "Snow peas", "Tomatoes"], plants.Where(p => p!["climbs"] is null).Select(p => (string)p!["name"]!).Order());
        Assert.Equal(0, (int?)plants.First(p => (string)p!["name"]! == "Tomatoes")!["heightCm"] ?? 0);
        var next = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Cucumbers"), bedId = "0190a000-0000-7000-8000-000000000001", start = "START_DIRECT", climbs = true });
        Assert.True((bool)next["needsSupport"]!);
        // Those there already stay quiet, though now it's known that they climb.
        var old = (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Where(p => (string)p!["id"]! != (string)next["id"]!).ToList();
        Assert.Equal(2, old.Count);
        Assert.All(old, p => Assert.DoesNotContain(Warnings(p!), w => w.Contains("climb", StringComparison.Ordinal)));
        // Until one is given something to climb: without it again, it's like any other.
        const string Bed = "0190a000-0000-7000-8000-000000000001";
        var cucumbers = old.Single(p => (string)p!["plantName"]! == "Cucumbers")!;
        var trellis = await api.AddAsync($"{Supports}?planting_id={cucumbers["id"]}", new { kind = "SUPPORT_KIND_TRELLIS", bedId = Bed, along = "EDGE_MIDDLE", heightCm = 180 });
        (await api.DeleteAsync($"{Supports}/{trellis["id"]}", Ct)).EnsureSuccessStatusCode();
        Assert.True((bool)(await PlantingAsync(api, (string)cucumbers["id"]!))["needsSupport"]!);
    }

    [Fact]
    public async Task Its_added_once_with_what_its_for_or_not_at_all()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var beans = (string)(await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, climbs = true }))["id"]!;
        var id = Guid.CreateVersion7().ToString();
        object Trellis(int height) => new { id, kind = "SUPPORT_KIND_TRELLIS", bedId = bed, along = "EDGE_NORTH", heightCm = height };
        for (var i = 0; i < 2; i++) Assert.Equal(id, (string)(await api.AddAsync($"{Supports}?planting_id={beans}", Trellis(180)))["id"]!);
        Assert.Single((await api.ReadAsync(Supports)).All("supports"));
        Assert.Equal(id, (string)(await PlantingAsync(api, beans))["supportId"]!);
        Assert.Equal(["id"], await (await api.PostAsJsonAsync(Supports, Trellis(200), Ct)).RefusedAsync());
        // Pressed twice at once, both are told it's there.
        for (var i = 0; i < 5; i++)
        {
            var (peas, own) = ((string)(await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Snow peas"), bedId = bed }))["id"]!, Guid.CreateVersion7().ToString());
            var pressed = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => api.AddAsync($"{Supports}?planting_id={peas}", new { id = own, kind = "SUPPORT_KIND_ARCH", bedId = bed, along = "EDGE_WEST", heightCm = 180 })));
            Assert.All(pressed, p => Assert.Equal(own, (string)p["id"]!));
            (await api.DeleteAsync($"{Supports}/{own}", Ct)).EnsureSuccessStatusCode();
        }

        // Gone, or up something already: nothing is added.
        foreach (var planting in new[] { beans, Guid.NewGuid().ToString() })
            Assert.Equal(["planting_id"], await (await api.PostAsJsonAsync($"{Supports}?planting_id={planting}", new { kind = "SUPPORT_KIND_ARCH", bedId = bed, along = "EDGE_SOUTH", heightCm = 180 }, Ct)).RefusedAsync());
        Assert.Single((await api.ReadAsync(Supports)).All("supports"));

        // A planting sent again with another support isn't the same one.
        var other = (string)(await TrellisAsync(api, bed, "EDGE_SOUTH"))["id"]!;
        var sent = Guid.CreateVersion7().ToString();
        await api.AddAsync("/potager/v1/plantings", new { id = sent, plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = id });
        Assert.Equal(["id"], await (await api.PostAsJsonAsync("/potager/v1/plantings", new { id = sent, plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = other }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task The_page_says_whats_wrong_and_leaves_it_where_it_is()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        using var alex = await foyer.SignInAsync("alex");
        async Task<string> PostAsync(string path, Dictionary<string, string> fields, string? page = null)
        {
            page ??= await alex.GetStringAsync(path, Ct);
            Assert.Matches(Handler(), page);
            (fields["__RequestVerificationToken"], fields["_handler"]) = (Token().Match(page).Groups[1].Value, "support");
            using var form = new FormUrlEncodedContent(fields);
            using var answer = await alex.PostAsync(path, form, Ct);
            Assert.True((int)answer.StatusCode < 400, answer.StatusCode.ToString());
            return WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));
        }

        static string Value(string page, string name) => Regex.Match(page, $"name=\"Form\\.{name}\" value=\"([^\"]*)\"").Groups[1].Value;
        var id = (string)(await TrellisAsync(api, bed))["id"]!;
        var open = await alex.GetStringAsync("/potager/supports/" + id, Ct);
        Dictionary<string, string> Higher(string high) => new() { ["Form.Revision"] = Value(open, "Revision"), ["Form.Kind"] = "Trellis", ["Form.Where"] = bed, ["Form.WasWhere"] = Value(open, "WasWhere"), ["Form.Along"] = "North", ["Form.WasAlong"] = Value(open, "WasAlong"), ["Form.High"] = high };
        // Turned while the page was open: only the height changes, and the trellis stays along the side it's on.
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { placement = new { xCm = 300, yCm = 300, turnDeg = 90 } });
        await PostAsync("/potager/supports/" + id, Higher("2.10"), open);
        var now = await OneAsync(api, id);
        Assert.Equal(("EDGE_EAST", 210), ((string)now["along"]!, (int)now["heightCm"]!));
        // And off the map, or made round.
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { });
        open = await alex.GetStringAsync("/potager/supports/" + id, Ct);
        var off = Higher("2.20");
        off["Form.Along"] = "Unspecified";
        await PostAsync("/potager/supports/" + id, off, open);
        Assert.Equal(220, (int)(await OneAsync(api, id))["heightCm"]!);
        var pot = await api.BedAsync(also: new { name = "Pot", kind = "BED_KIND_POT", shape = "BED_SHAPE_ROUND", widthCm = 40 });
        await PostAsync("/potager/supports/new", new() { ["Form.Id"] = Guid.CreateVersion7().ToString(), ["Form.Kind"] = "Stakes", ["Form.Where"] = pot, ["Form.Along"] = "North", ["Form.High"] = "1.5" });
        Assert.Equal(2, (await api.ReadAsync(Supports)).All("supports").Count);

        // Standing by itself, with no line drawn: it says so, by the map and not only under a box further down.
        var area = (string)(await api.ReadAsync("/potager/v1/areas")).All("areas")[0]!["id"]!;
        var nowhere = await PostAsync("/potager/supports/new", new() { ["Form.Id"] = Guid.CreateVersion7().ToString(), ["Form.Kind"] = "Fence", ["Form.Where"] = "area:" + area, ["Form.High"] = "1.8", ["Form.Name"] = "Side" });
        Assert.Matches("(?s)There's no line yet.*?data-map=\"line\".*?value=\"Side\"", nowhere);
        Assert.Equal(2, (await api.ReadAsync(Supports)).All("supports").Count);

        // What it was for is removed meanwhile: it says so, and sent again it's added once, by itself.
        var gone = Guid.NewGuid().ToString();
        var path = $"/potager/supports/new?bed={bed}&planting={gone}";
        Dictionary<string, string> fields = new() { ["Form.Id"] = Guid.CreateVersion7().ToString(), ["Form.For"] = gone, ["Form.Kind"] = "Arch", ["Form.Where"] = bed, ["Form.Along"] = "Middle", ["Form.High"] = "2" };
        var said = await PostAsync(path, fields);
        Assert.Contains("has been finished or removed. Save again", said, StringComparison.Ordinal);
        Assert.Equal(("", fields["Form.Id"]), (Value(said, "For"), Value(said, "Id")));
        fields["Form.For"] = "";
        await PostAsync(path, fields);
        Assert.Equal(3, (await api.ReadAsync(Supports)).All("supports").Count);
    }

    [Fact]
    public async Task Whats_moved_leaves_its_trellis_and_a_removed_bed_says_what_goes()
    {
        var (foyer, api, _, bed) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var (trellis, side) = ((string)(await TrellisAsync(api, bed))["id"]!, await api.BedAsync("Side bed"));
        var beans = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, supportId = trellis, climbs = true });
        beans["bedId"] = side;
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + beans["id"], beans, Ct)).EnsureSuccessStatusCode();
        beans = await PlantingAsync(api, (string)beans["id"]!);
        Assert.Equal(("", true), ((string?)beans["supportId"] ?? "", (bool)beans["needsSupport"]!));
        // Said again, it does climb the one next door.
        beans["supportId"] = trellis;
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + beans["id"], beans, Ct)).EnsureSuccessStatusCode();
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("What's on it to climb goes too: trellis. That leaves the beans in Side bed with nothing to climb.", WebUtility.HtmlDecode(await alex.GetStringAsync($"/potager/beds/{bed}/edit", Ct)), StringComparison.Ordinal);
        Assert.DoesNotContain("goes too", WebUtility.HtmlDecode(await alex.GetStringAsync($"/potager/beds/{side}/edit", Ct)), StringComparison.Ordinal);
    }
}
