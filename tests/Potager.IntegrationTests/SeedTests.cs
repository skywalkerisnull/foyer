using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;

namespace Potager.IntegrationTests;

public partial class SeedTests(Services services)
{
    private const string Seeds = "/potager/v1/seed-packets";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private Task<Arrangement> StartAsync() => Garden.StartAsync(services, split: false, ["potager"]);

    private static async Task<JsonNode[]> PacketsAsync(HttpClient api, params object[] packets) => [.. (await api.AddAsync(Seeds + ":add", new { packets })).All("packets").Select(p => p!)];
    private static async Task<JsonNode> PacketAsync(HttpClient api, object packet) => Assert.Single(await PacketsAsync(api, packet));
    private static async Task<JsonNode> SeeAsync(HttpClient api, JsonNode packet) => await api.ReadAsync($"{Seeds}/{(string)packet["id"]!}");

    [Fact]
    public async Task A_box_of_packets_goes_in_at_once_or_not_at_all()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var refused = await (await api.PostAsJsonAsync(Seeds + ":add", new { packets = new object[] { new { plantName = "Beans" }, new { plantName = " " }, new { plantName = "Okra", variety = new string('x', 61), packedOn = Garden.Day(1) } } }, Ct)).RefusedAsync();
        Assert.Equal(["packets[1].plant_name", "packets[2].variety", "packets[2].packed_on"], refused);
        Assert.Empty((await api.ReadAsync(Seeds)).All("packets"));
        Assert.DoesNotContain((await api.ReadAsync("/potager/v1/plants")).All("plants"), p => (string)p!["name"]! == "Okra");
        Assert.Equal(["packets"], await (await api.PostAsJsonAsync(Seeds + ":add", new { }, Ct)).RefusedAsync());

        var added = await PacketsAsync(api, new { plantName = "beans", variety = "Blue Lake", packedOn = Garden.Day(-30) }, new { plantName = "Basil", left = "SEED_LEFT_NEARLY_OUT", origin = "SEED_ORIGIN_GIVEN" });
        Assert.Equal(["Beans", "Basil"], added.Select(p => (string)p["plantName"]!));
        Assert.Equal(("SEED_LEFT_PLENTY", "SEED_ORIGIN_BOUGHT", "SEED_AGE_GOOD"), ((string)added[0]["left"]!, (string)added[0]["origin"]!, (string)added[0]["age"]!));
        // Nobody has said how long basil keeps, so nothing is said of its age.
        Assert.Equal("SEED_AGE_UNSPECIFIED", (string)added[1]["age"]!);
        Assert.Equal(["Basil", "Beans"], (await api.ReadAsync(Seeds)).All("packets").Select(p => (string)p!["plantName"]!));
    }

    [Fact]
    public async Task A_plant_nobody_knew_is_made_from_its_name()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        // Two boxes at once with the same new plant are still one plant.
        await Task.WhenAll(PacketsAsync(api, new { plantName = " Purple  okra " }, new { plantName = "purple okra", variety = "Burgundy" }), PacketsAsync(api, new { plantName = "Purple Okra" }));
        var okra = Assert.Single((await api.ReadAsync("/potager/v1/plants")).All("plants"), p => string.Equals((string)p!["name"]!, "purple okra", StringComparison.OrdinalIgnoreCase))!;
        Assert.Equal((true, 0, 0), ((bool)okra["chosen"]!, (int)okra["sowFrom"]!, (int)okra["daysFrom"]!));
        Assert.Equal(3, (await api.ReadAsync(Seeds)).All("packets").Count(p => (string)p!["plantId"]! == (string)okra["id"]!));
        // It has seed, so it stays.
        Assert.Equal(["id"], await (await api.DeleteAsync("/potager/v1/plants/" + (string)okra["id"]!, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task Planting_from_a_packet_takes_some_and_remembers_it()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var packet = await PacketAsync(api, new { plantName = "Beans", variety = "Blue Lake", seedsLeft = 30, daysFrom = 55 });
        var id = (string)packet["id"]!;
        var planting = await api.AddAsync("/potager/v1/plantings", new { packetId = id, bedId = bed, seedsUsed = 12, packetLeft = "SEED_LEFT_SOME" });
        // Its own days, not the plant's 60.
        Assert.Equal(("Beans", "Blue Lake", Garden.Day(55)), ((string)planting["plantName"]!, (string)planting["variety"]!, (string)planting["readyOn"]!));
        var after = (await SeeAsync(api, packet))["packet"]!;
        Assert.Equal((18, "SEED_LEFT_SOME"), ((int)after["seedsLeft"]!, (string)after["left"]!));

        // Two at once both take from it, and the last of them is none.
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => api.AddAsync("/potager/v1/plantings", new { packetId = id, bedId = bed, seedsUsed = 9 })));
        after = (await SeeAsync(api, packet))["packet"]!;
        Assert.Equal((0, "SEED_LEFT_NONE"), ((int)after["seedsLeft"]!, (string)after["left"]!));
        Assert.Empty((await api.ReadAsync(Seeds)).All("packets"));
        Assert.Single((await api.ReadAsync(Seeds + "?used_up=true")).All("packets"));

        // An update can't change where it came from, and it outlives its packet.
        planting["packetId"] = "";
        planting["cameUp"] = "CAME_UP_PATCHY";
        using (var put = await api.PutAsJsonAsync("/potager/v1/plantings/" + (string)planting["id"]!, planting, Ct)) Assert.Equal(id, (string)JsonNode.Parse(await put.Content.ReadAsStringAsync(Ct))!["packetId"]!);
        (await api.DeleteAsync($"{Seeds}/{id}", Ct)).EnsureSuccessStatusCode();
        Assert.All((await api.ReadAsync("/potager/v1/plantings")).All("plantings"), p => Assert.Equal(("", "Blue Lake"), ((string)p!["packetId"]!, (string)p["variety"]!)));

        var basil = await PacketAsync(api, new { plantName = "Basil" });
        Assert.Equal(["packet_id"], await (await api.PostAsJsonAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), packetId = (string)basil["id"]!, bedId = bed }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task Seedlings_need_no_packet()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var packet = await PacketAsync(api, new { plantName = "Tomatoes", variety = "Roma" });
        var planting = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Tomatoes"), bedId = await api.BedAsync(), start = "START_SEEDLING" });
        Assert.Equal(("", ""), ((string)planting["packetId"]!, (string)planting["variety"]!));
        Assert.Empty((await SeeAsync(api, packet)).All("sowings"));
    }

    [Fact]
    public async Task Seed_kept_from_a_finished_planting_is_a_packet()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var from = await PacketAsync(api, new { plantName = "Beans", variety = "Blue Lake" });
        var planting = (string)(await api.AddAsync("/potager/v1/plantings", new { packetId = (string)from["id"]!, bedId = await api.BedAsync(), startedOn = Garden.Day(-80) }))["id"]!;

        // Harvesting is a child's; the seed box isn't.
        var harvest = new { harvest = new { id = Guid.CreateVersion7().ToString(), plantingId = planting, amount = 200, unit = "HARVEST_UNIT_GRAM" }, saveSeed = true };
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/potager/v1/harvests", harvest, Ct)).StatusCode);
        var kept = (string)(await api.AddAsync("/potager/v1/harvests", harvest))["savedPacketId"]!;
        await api.AddAsync("/potager/v1/harvests", harvest);
        await api.AddAsync($"/potager/v1/plantings/{planting}:finish", new { outcome = "OUTCOME_WELL", saveSeed = true });
        await api.AddAsync($"/potager/v1/plantings/{planting}:finish", new { outcome = "OUTCOME_WELL", saveSeed = true });

        var saved = (await api.ReadAsync(Seeds)).All("packets").Where(p => (string)p!["origin"]! == "SEED_ORIGIN_SAVED").ToList();
        Assert.Equal(2, saved.Count);
        Assert.Contains(saved, p => (string)p!["id"]! == kept);
        Assert.All(saved, p => Assert.Equal(("Blue Lake", Garden.Day(0), planting), ((string)p!["variety"]!, (string)p["packedOn"]!, (string)p["savedFrom"]!)));
    }

    [Fact]
    public async Task Seed_kept_isnt_lost_when_someone_else_finished_first()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var planting = await api.PlantingAsync("Beans", await api.BedAsync(), 80, 1);
        await api.AddAsync($"/potager/v1/plantings/{planting}:finish", new { outcome = "OUTCOME_WELL" });
        var mine = new { outcome = "OUTCOME_FAILED", finishedOn = Garden.Day(-1), saveSeed = true };
        await Task.WhenAll(api.AddAsync($"/potager/v1/plantings/{planting}:finish", mine), api.AddAsync($"/potager/v1/plantings/{planting}:finish", mine));
        var kept = Assert.Single((await api.ReadAsync(Seeds)).All("packets"))!;
        Assert.Equal((planting, Garden.Day(-1)), ((string)kept["savedFrom"]!, (string)kept["packedOn"]!));
        Assert.Equal("OUTCOME_WELL", (string)Assert.Single((await api.ReadAsync("/potager/v1/plantings")).All("plantings"))!["outcome"]!);
    }

    [Fact]
    public async Task The_same_packets_sent_twice_go_in_once()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var (one, two, more) = (Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString());
        object[] box = [new { id = one, plantName = "Beans", variety = "Blue Lake" }, new { id = two, plantName = "Purple okra" }];
        await Task.WhenAll(PacketsAsync(api, box), PacketsAsync(api, box));
        // The answer was lost, and they'd thought of another by the time they pressed again.
        var again = await PacketsAsync(api, [.. box, new { id = more, plantName = "Basil" }]);
        Assert.Equal((one, two, more), ((string)again[0]["id"]!, (string)again[1]["id"]!, (string)again[2]["id"]!));
        Assert.Equal(3, (await api.ReadAsync(Seeds)).All("packets").Count);
        Assert.Equal(["packets[0].id"], await (await api.PostAsJsonAsync(Seeds + ":add", new { packets = new[] { new { id = one, plantName = "Carrots" } } }, Ct)).RefusedAsync());
    }

    /// <summary>Sown on a phone with no connection, and the packet removed before it was sent.</summary>
    [Fact]
    public async Task A_sowing_outlives_its_packet()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var packet = await PacketAsync(api, new { plantName = "Beans", variety = "Blue Lake" });
        var bed = await api.BedAsync();
        var page = await alex.GetStringAsync("/potager/plantings/new", Ct);
        var value = $"packet:{(string)packet["id"]!}:{(string)packet["plantId"]!}:Blue Lake";
        Assert.Contains($"value=\"{value}\"", page);
        (await api.DeleteAsync($"{Seeds}/{(string)packet["id"]!}", Ct)).EnsureSuccessStatusCode();
        var form = new Dictionary<string, string>
        {
            ["_handler"] = "planting", ["__RequestVerificationToken"] = TokenOf().Match(page).Groups[1].Value,
            ["Form.Id"] = Guid.CreateVersion7().ToString(), ["Form.Plant"] = value, ["Form.Left"] = "Some", ["Form.Bed"] = bed, ["Form.Started"] = Garden.Day(-1),
        };
        // Twice, as when the answer is lost.
        for (var i = 0; i < 2; i++)
        {
            using var answer = await alex.SendAsync(new(HttpMethod.Post, "/potager/plantings/new") { Content = new FormUrlEncodedContent(form), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
            Assert.EndsWith("/potager/garden", answer.Headers.Location!.ToString());
        }

        var sown = Assert.Single((await api.ReadAsync("/potager/v1/plantings")).All("plantings"))!;
        Assert.Equal(("Beans", "Blue Lake", "", Garden.Day(-1)), ((string)sown["plantName"]!, (string)sown["variety"]!, (string)sown["packetId"]!, (string)sown["startedOn"]!));
        // With nothing to say what it was, it can't be.
        Assert.Contains("packet_id", await (await api.PostAsJsonAsync("/potager/v1/plantings", new { packetId = (string)packet["id"]!, bedId = bed }, Ct)).RefusedAsync());
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenOf();

    [Fact]
    public async Task A_packet_says_how_its_sowings_went()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var packet = await PacketAsync(api, new { plantName = "Radishes" });
        var planting = await api.AddAsync("/potager/v1/plantings", new { packetId = (string)packet["id"]!, bedId = await api.BedAsync(), startedOn = Garden.Day(-50) });
        planting["cameUp"] = "CAME_UP_WELL";
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + (string)planting["id"]!, planting, Ct)).EnsureSuccessStatusCode();
        await api.AddAsync($"/potager/v1/plantings/{(string)planting["id"]!}:finish", new { outcome = "OUTCOME_SO_SO" });
        var sowing = Assert.Single((await SeeAsync(api, packet)).All("sowings"))!;
        Assert.Equal(("Back fence", "CAME_UP_WELL", "OUTCOME_SO_SO"), ((string)sowing["bedName"]!, (string)sowing["cameUp"]!, (string)sowing["outcome"]!));
    }

    [Fact]
    public async Task Only_those_who_plan_change_the_seed_box()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var packet = await PacketAsync(api, new { plantName = "Beans" });
        var one = $"{Seeds}/{(string)packet["id"]!}";
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Seeds + ":add", new { packets = new[] { new { plantName = "Peas" } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync(one, packet, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync(one, Ct)).StatusCode);
        foreach (var path in (string[])[Seeds, one, "/potager/v1/seeds-to-buy"]) Assert.Equal(HttpStatusCode.OK, (await child.GetAsync(path, Ct)).StatusCode);

        // Two changing it from the same page: the second is told.
        packet["left"] = "SEED_LEFT_SOME";
        (await api.PutAsJsonAsync(one, packet, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync(one, packet, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task The_guide_puts_what_we_have_seed_for_first()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        // These three can go in all year.
        await PacketsAsync(api, new { plantName = "Silverbeet", variety = "Fordhook" }, new { plantName = "Beetroot", useBy = Garden.Day(-1) });
        var beetroot = (await api.ReadAsync("/potager/v1/plants")).All("plants").Single(p => (string)p!["name"]! == "Beetroot")!;
        beetroot["chosen"] = true;
        (await api.PutAsJsonAsync("/potager/v1/plants/" + (string)beetroot["id"]!, beetroot, Ct)).EnsureSuccessStatusCode();
        var plants = (await api.ReadAsync("/potager/v1/planting-guide")).All("plants");
        Assert.Equal(["Silverbeet", "Beetroot"], plants.Take(2).Select(p => (string)p!["plant"]!["name"]!));
        Assert.Equal("Fordhook", (string)Assert.Single(plants[0]!.All("packets"))!["variety"]!);
        // Old seed is shown, but there's more to buy.
        Assert.Equal("SEED_AGE_OLD", (string)Assert.Single(plants[1]!.All("packets"))!["age"]!);
        var buy = Assert.Single((await api.ReadAsync("/potager/v1/seeds-to-buy")).All("seeds"))!;
        Assert.Equal(("Beetroot", "What's here is probably too old."), ((string)buy["plantName"]!, (string)buy["why"]!));
    }
}
