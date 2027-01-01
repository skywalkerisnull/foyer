using System.Net;
using System.Text.Json;

namespace Foyer.Tests;

/// <summary>What each app does at a move: what stays is put away with the old home, and taking it back puts everything where it was.</summary>
public sealed partial class MovingTests
{
    private static readonly string[] AllOfThem = ["mise", "potager", "tablinum"];

    private Task<Arrangement> WithPartsAsync(bool split) => Arrangement.StartAsync(services, split, AllOfThem,
        () => [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, "--Push:Enabled=false");

    private static async Task<string> AddAsync(HttpClient api, string path, object body, string? of = null)
    {
        var made = await SendAsync(api, HttpMethod.Post, path, body);
        return (of is null ? made : made.GetProperty(of)).GetProperty("id").GetString()!;
    }

    /// <summary>Everything in these, but for when it was last changed.</summary>
    private static async Task<string> AllAsync(Arrangement foyer)
    {
        List<string> all = [];
        foreach (var (table, key) in new[] { ("tablinum.things", "id"), ("tablinum.jobs", "id"), ("tablinum.job_things", "thing_id"), ("tablinum.papers", "id"), ("tablinum.work", "id"), ("tablinum.trades", "id"), ("tablinum.rooms", "id"),
            ("potager.beds", "id"), ("potager.areas", "id"), ("potager.supports", "id"), ("potager.plantings", "id"), ("potager.plants", "id"), ("mise.takeaway_places", "id") })
            all.Add($"{table} {await AskAsync(foyer, $"SELECT string_agg((to_jsonb(t) - 'updated_at' - 'revision')::text, ',' ORDER BY {key}) FROM {table} t")}");
        return string.Join('\n', all);
    }

    private static Dictionary<string, string> Ids(JsonElement list, string of) => list.GetProperty(of).EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("id").GetString()!);

    private static async Task<(string Id, string To)> ComingAsync(HttpClient api)
    {
        var move = (await MovingAsync(api)).GetProperty("move");
        return (move.GetProperty("id").GetString()!, move.GetProperty("to").GetProperty("id").GetString()!);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task What_stays_is_left_with_the_old_home_and_comes_back(bool split)
    {
        await using var foyer = await WithPartsAsync(split);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        const string House = "/tablinum/v1/", Yard = "/potager/v1/";
        var gutters = await AddAsync(alex, House + "things", new { name = "Gutters", place = "Outside", kind = "THING_KIND_BUILDING" });
        var dishwasher = await AddAsync(alex, House + "things", new { name = "Dishwasher", place = "Kitchen", kind = "THING_KIND_APPLIANCE" });
        var fridge = await AddAsync(alex, House + "things", new { name = "Fridge", place = "kitchen", kind = "THING_KIND_APPLIANCE" });
        object every = new { every = new { count = 3, unit = "UNIT_MONTHS" } };
        var wipe = await AddAsync(alex, House + "jobs", new { thingId = dishwasher, name = "Wipe the seals", schedule = every, nextDue = Day(3), also = new { things = new[] { new { thingId = fridge } } } });
        await AddAsync(alex, House + "jobs", new { thingId = gutters, name = "Clear the gutters", schedule = every, nextDue = Day(4) });
        await AddAsync(alex, House + "jobs", new { name = "Spray for ants", schedule = every, nextDue = Day(5) });
        var paper = await AddAsync(alex, House + $"things/{dishwasher}/papers", new { kind = "PAPER_KIND_MANUAL", name = "Book", content = "%PDF-1.4\n%%EOF"u8.ToArray() });
        var plumber = await AddAsync(alex, House + "trades", new { name = "Pip's Plumbing", does = "Plumber" });
        await AddAsync(alex, House + "work", new { thingId = dishwasher, what = "New hose", tradeId = plumber });
        var noodles = await AddAsync(alex, "/mise/v1/takeaway-places", new { name = "Noodle Hut" });

        var area = await AddAsync(alex, Yard + "areas", new { name = "Garden", widthCm = 900, lengthCm = 600 });
        object At(int x) => new { areaId = area, xCm = x, yCm = 100 };
        var plot = await AddAsync(alex, Yard + "beds", new { name = "Long bed", kind = "BED_KIND_BED", widthCm = 200, lengthCm = 90, placement = At(200) });
        var box = await AddAsync(alex, Yard + "beds", new { name = "Box", kind = "BED_KIND_RAISED", widthCm = 180, lengthCm = 90, reservoirLitres = 60, placement = At(500) });
        var plants = Ids(await SendAsync(alex, HttpMethod.Get, Yard + "plants"), "plants");
        var (ends, goesOn) = (await AddAsync(alex, Yard + "plantings", new { plantId = plants["Carrots"], bedId = plot, startedOn = Day(-20) }), await AddAsync(alex, Yard + "plantings", new { plantId = plants["Basil"], bedId = box, startedOn = Day(-20) }));
        await AddAsync(alex, Yard + "supports", new { kind = "SUPPORT_KIND_FENCE", areaId = area, x1Cm = 0, y1Cm = 10, x2Cm = 400, y2Cm = 10, heightCm = 150, name = "Side fence" });
        await DoAsync(foyer, "UPDATE potager.beds SET water_factor = 1.75 WHERE reservoir_litres IS NOT NULL; UPDATE potager.plants SET sow_from = 2, sow_to = 3, months_for = NULL WHERE name = 'Basil'");

        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        await UntilAsync(foyer, "SELECT count(*) FROM home.homes WHERE climate_to IS NOT NULL AND look_at IS NULL AND name = 'Fernmere'", "1");
        // Somewhere with other months, whatever the made-up weather comes to.
        await DoAsync(foyer, "UPDATE home.weather_place SET climate = 2; UPDATE home.homes SET climate = 3 WHERE name = 'Fernmere'");
        var (id, to) = await ComingAsync(alex);
        var things = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/things")).GetProperty("things").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        Assert.Equal("MOVING_WAY_STAYS", things["Gutters"].GetProperty("guess").GetString());
        Assert.Equal("MOVING_WAY_STAYS", things["Long bed"].GetProperty("guess").GetString());
        Assert.Equal("MOVING_WAY_UNSPECIFIED", things["Box"].GetProperty("guess").GetString());
        Assert.Equal("1 paper, 1 job", things["Dishwasher"].GetProperty("about").GetString());
        Assert.True(things["Noodle Hut"].GetProperty("kept").GetBoolean());
        await SendAsync(alex, HttpMethod.Post, "/v1/moving/things", new
        {
            said = new object[]
            {
                new { part = "tablinum", id = dishwasher, way = "MOVING_WAY_GONE" }, new { part = "tablinum", id = fridge, way = "MOVING_WAY_COMES" }, new { part = "tablinum", id = plumber, way = "MOVING_WAY_STAYS" },
                new { part = "mise", id = noodles, way = "MOVING_WAY_STAYS" }, new { part = "potager", id = box, way = "MOVING_WAY_COMES" }, new { part = "potager", id = Guid.NewGuid(), way = "MOVING_WAY_GONE" },
            },
        });
        var before = await AllAsync(foyer);
        var look = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/preview")).GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Where you are", "Mise", "Potager", "Tablinum"], look.Order(StringComparer.Ordinal).OrderBy(t => t != "Where you are"));
        Assert.Equal(before, await AllAsync(foyer));

        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to });
        var after = await MovingAsync(alex);
        Assert.Empty(after.GetProperty("stillChanging").EnumerateArray());
        Assert.Contains("Draw the new garden", after.GetProperty("needs").EnumerateArray().Select(n => n.GetProperty("title").GetString()));
        Assert.Equal(["Fridge"], Ids(await SendAsync(alex, HttpMethod.Get, House + "things"), "things").Keys);
        // The round goes on for what came, and the others stop.
        var jobs = (await SendAsync(alex, HttpMethod.Get, House + "jobs")).GetProperty("jobs").EnumerateArray().ToList();
        Assert.Equal([wipe], jobs.Select(j => j.GetProperty("id").GetString()));
        Assert.Equal(fridge, jobs[0].GetProperty("thingId").GetString());
        Assert.Empty((await SendAsync(alex, HttpMethod.Get, House + "trades")).GetProperty("trades").EnumerateArray());
        Assert.Empty((await SendAsync(alex, HttpMethod.Get, "/mise/v1/takeaway-places")).GetProperty("places").EnumerateArray());
        // Still there to read.
        using (var file = await alex.GetAsync(House + $"papers/{paper}/file", Ct)) Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        var garden = await SendAsync(alex, HttpMethod.Get, Yard + "garden");
        Assert.Empty(garden.GetProperty("areas").EnumerateArray());
        Assert.Equal(["Box"], Ids(garden, "beds").Keys);
        Assert.Equal("1.20", await AskAsync(foyer, "SELECT water_factor::text FROM potager.beds WHERE name = 'Box' AND area_id IS NULL"));
        Assert.Equal("t", await AskAsync(foyer, $"SELECT CASE WHEN (SELECT finished_on IS NOT NULL AND bed_id IS NULL FROM potager.plantings WHERE id = '{ends}') AND (SELECT finished_on IS NULL AND bed_id IS NOT NULL FROM potager.plantings WHERE id = '{goesOn}') THEN 't' ELSE 'f' END"));
        Assert.Equal("2 3", await AskAsync(foyer, "SELECT sow_from || ' ' || sow_to FROM potager.plants WHERE name = 'Basil'"));
        Assert.NotEqual("0", await AskAsync(foyer, "SELECT count(*) FROM potager.plants WHERE months_for = 3"));
        var old = after.GetProperty("homes").EnumerateArray().Single(h => h.GetProperty("until").GetString()!.Length > 0).GetProperty("id").GetString();
        var left = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/homes/" + old)).GetProperty("left").EnumerateArray().ToDictionary(l => l.GetProperty("title").GetString()!, l => l.GetProperty("things").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(["Gutters", "Dishwasher"], left["Things"].OrderDescending());
        Assert.Equal(["Book"], left["Papers"]);
        Assert.Equal(["Long bed"], left["Beds and pots"]);
        Assert.Equal(["Noodle Hut"], left["Takeaway places"]);

        Assert.Equal("1.75", await AskAsync(foyer, "SELECT water_factor::text FROM potager.beds_before_move"));
        // A name the old bed had can be used again, and both are there once it's taken back.
        var again = await AddAsync(alex, Yard + "beds", new { name = "Long bed", kind = "BED_KIND_POT" });
        await SendAsync(alex, HttpMethod.Delete, Yard + "beds/" + again);
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id });
        Assert.Equal(before, await AllAsync(foyer));
        Assert.Empty((await MovingAsync(alex)).GetProperty("stillChanging").EnumerateArray());

        // And once more, as they said: twice is no different from once.
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to });
        Assert.Equal(["Fridge"], Ids(await SendAsync(alex, HttpMethod.Get, House + "things"), "things").Keys);
        await AddAsync(alex, Yard + "beds", new { name = "Long bed", kind = "BED_KIND_POT" });
        await AddAsync(alex, House + "things", new { name = "Gate", place = "Outside", kind = "THING_KIND_BUILDING" });
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id });
        Assert.Equal(["Box", "Long bed", "Long bed (Mallee Hollow)"], Ids(await SendAsync(alex, HttpMethod.Get, Yard + "garden"), "beds").Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Dishwasher", "Fridge", "Gate", "Gutters"], Ids(await SendAsync(alex, HttpMethod.Get, House + "things"), "things").Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task One_that_was_not_running_changes_over_by_itself()
    {
        await using var foyer = await WithPartsAsync(split: true);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        await AddAsync(alex, "/tablinum/v1/things", new { name = "Gutters", kind = "THING_KIND_BUILDING" });
        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        var (id, to) = await ComingAsync(alex);
        await foyer.StopOneAsync("tablinum");
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to });
        Assert.Equal("", await AskAsync(foyer, "SELECT left_with FROM tablinum.things"));
        await foyer.StartOneAsync("tablinum");
        for (var i = 0; i < 400 && await AskAsync(foyer, "SELECT left_with FROM tablinum.things") != id; i++) await Task.Delay(100, Ct);
        Assert.Equal(id, await AskAsync(foyer, "SELECT left_with FROM tablinum.things"));
        // Only an adult is told any of it, whoever asks the part itself.
        using var child = await foyer.ApiAsync("child");
        using var refused = await child.GetAsync("/tablinum/_parts/moving/after", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
