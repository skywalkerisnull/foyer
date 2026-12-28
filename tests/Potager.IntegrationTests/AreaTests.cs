using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;

namespace Potager.IntegrationTests;

/// <summary>The garden's areas, each with a map of its own (docs/adr/0016). Every one here is invented.</summary>
public partial class AreaTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private async Task<(Arrangement Foyer, HttpClient Api)> StartAsync()
    {
        var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        var api = await foyer.ApiAsync("parent");
        await api.ReadAsync("/v1/assistants");
        return (foyer, api);
    }

    private static Task<JsonNode> PlaceAsync(HttpClient api, string bed, string area, int x, int y, int turn = 0) =>
        api.AddAsync($"/potager/v1/beds/{bed}:place", new { widthCm = 180, lengthCm = 90, placement = new { areaId = area, xCm = x, yCm = y, turnDeg = turn } });
    private static async Task<JsonNode> BedAsync(HttpClient api, string id) => (await api.ReadAsync("/potager/v1/garden")).All("beds").First(b => (string)b!["id"]! == id)!;
    private static string? AreaOf(JsonNode bed) => (string?)bed["placement"]?["areaId"];

    [Fact]
    public async Task With_one_area_nothing_asks_which()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var area = await api.AreaAsync("Back yard");
        var bed = await api.BedAsync();
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { widthCm = 180, lengthCm = 90, placement = new { xCm = 200, yCm = 200 } });
        var now = await BedAsync(api, bed);
        Assert.Equal((area, ""), (AreaOf(now), (string?)now["areaName"] ?? ""));
        using var alex = await foyer.SignInAsync("alex");
        foreach (var page in (string[])["garden", "garden/edit", "jobs"]) Assert.DoesNotContain("Back yard</a>", await alex.GetStringAsync("/potager/" + page, Ct), StringComparison.Ordinal);
        Assert.DoesNotContain((await alex.ReadAsync("/potager/offline/data")).All("saves"), s => ((string)s!["url"]!).Contains("/garden/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_bed_moves_to_another_area_with_all_thats_its_own_and_back()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var (yard, patio) = (await api.AreaAsync("Back yard"), await api.AreaAsync("Patio", 500, 400));
        var bed = await api.BedAsync("Box 1");
        // With two, it has to be said which.
        Assert.Equal(["placement.area_id"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{bed}:place", new { widthCm = 180, lengthCm = 90, placement = new { xCm = 200, yCm = 200 } }, Ct)).RefusedAsync());
        await PlaceAsync(api, bed, yard, 700, 500, 45);
        var planted = await api.PlantingAsync("Basil", bed, 30, 0);

        // Where it was is outside a smaller area: a place there is said.
        Assert.Equal(["placement.x_cm", "placement.y_cm"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{bed}:place", new { placement = new { areaId = patio, xCm = 700, yCm = 500 } }, Ct)).RefusedAsync());
        var move = (string)(await PlaceAsync(api, bed, patio, 250, 200, 45))["moveId"]!;
        var now = await BedAsync(api, bed);
        Assert.Equal((patio, "Patio", planted), (AreaOf(now), (string)now["areaName"]!, (string)now.All("growing")[0]!["plantingId"]!));
        // The lists that go across them say which.
        Assert.StartsWith("Box 1, Patio.", (string)(await api.ReadAsync("/potager/v1/jobs")).All("jobs").First(j => ((string)j!["title"]!).StartsWith("Pick", StringComparison.Ordinal))!["detail"]!, StringComparison.Ordinal);
        Assert.Equal("Patio", (string)(await api.ReadAsync("/potager/v1/plantings")).All("plantings")[0]!["areaName"]!);

        // A move without an area stays in the one it's in, and undo goes back to the other.
        await api.AddAsync($"/potager/v1/garden/moves/{move}:undo", new { });
        now = await BedAsync(api, bed);
        Assert.Equal((yard, 700, 45), (AreaOf(now), (int)now["placement"]!["xCm"]!, (int)now["placement"]!["turnDeg"]!));
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { placement = new { xCm = 100, yCm = 100 } });
        Assert.Equal(yard, AreaOf(await BedAsync(api, bed)));
    }

    [Fact]
    public async Task An_area_goes_only_when_its_empty()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var (yard, patio) = (await api.AreaAsync("Back yard"), await api.AreaAsync("Patio"));
        Assert.Equal(["name"], await (await api.PostAsJsonAsync("/potager/v1/areas", new { name = "patio", widthCm = 500, lengthCm = 500 }, Ct)).RefusedAsync());
        var bed = await api.BedAsync();
        await PlaceAsync(api, bed, patio, 200, 200);
        Assert.Equal(["id"], await (await api.DeleteAsync("/potager/v1/areas/" + patio, Ct)).RefusedAsync());
        var move = (string)(await PlaceAsync(api, bed, yard, 200, 200))["moveId"]!;
        (await api.DeleteAsync("/potager/v1/areas/" + patio, Ct)).EnsureSuccessStatusCode();
        // The bed is as it was moved, and there's no going back to what's gone.
        Assert.Equal(yard, AreaOf(await BedAsync(api, bed)));
        Assert.Null((await api.AddAsync($"/potager/v1/garden/moves/{move}:undo", new { }))["bed"]);
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync("/potager/v1/areas/" + yard, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_one_last_looked_at_is_opened_again_and_every_one_is_kept_for_offline()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var (yard, patio) = (await api.AreaAsync("Back yard"), await api.AreaAsync("Patio"));
        await PlaceAsync(api, await api.BedAsync("Box 1"), yard, 200, 200);
        await PlaceAsync(api, await api.BedAsync("Box 2"), patio, 200, 200);
        await api.BedAsync("Trough");
        using var alex = await foyer.SignInAsync("alex");
        async Task<string> ShownAsync(string page) => Current().Match(await alex.GetStringAsync("/potager/" + page, Ct)).Groups[1].Value;
        Assert.Equal("Back yard", await ShownAsync("garden"));
        // The phone fetching it to keep isn't someone looking.
        using (var kept = new HttpRequestMessage(HttpMethod.Get, "/potager/garden/" + patio) { Headers = { { "Sec-Fetch-Dest", "empty" } } }) (await alex.SendAsync(kept, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Back yard", await ShownAsync("garden"));
        var page = await alex.GetStringAsync("/potager/garden/" + patio, Ct);
        Assert.Contains(">Box 2</a></h2>", page, StringComparison.Ordinal);
        Assert.DoesNotContain(">Box 1</a></h2>", page, StringComparison.Ordinal);
        // What isn't on a map can go on any.
        Assert.Contains(">Trough</a></h2>", page, StringComparison.Ordinal);
        Assert.Equal("Patio", await ShownAsync("garden"));
        Assert.Equal("Patio", await ShownAsync("garden/edit"));
        Assert.Equal(["/potager/garden/" + yard, "/potager/garden/" + patio], (await alex.ReadAsync("/potager/offline/data")).All("saves").Select(s => (string)s!["url"]!).Where(u => u.Contains("/garden/", StringComparison.Ordinal)));

        // A link to one that's gone shows the garden.
        Assert.Equal("Patio", await ShownAsync("garden/" + Guid.NewGuid()));
    }

    [Fact]
    public async Task Where_can_this_go_looks_in_every_area_and_says_which()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var (yard, patio) = (await api.AreaAsync("Back yard"), await api.AreaAsync("Patio", north: 90));
        foreach (var (name, area) in ((string, string)[])[("Box 1", yard), ("Box 2", patio)])
        {
            var bed = await api.BedAsync(name);
            await PlaceAsync(api, bed, area, 300, 300);
            await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Basil"), bedId = bed, startedOn = Garden.Day(-3), patch = new { xCm = 0, yCm = 0, widthCm = 90, lengthCm = 90 } });
        }

        // Each by the north of its own map.
        Assert.Equal([("Box 1", "Back yard", "east end"), ("Box 2", "Patio", "south end")], (await api.ReadAsync("/potager/v1/planting-guide")).All("free").Select(f => ((string)f!["bedName"]!, (string)f["areaName"]!, (string)f["where"]!)));
    }

    [GeneratedRegex("aria-current=\"page\">([^<]*)</a>\\s*(?:<a [^>]*>[^<]*</a>\\s*)*</nav>\\s*<div class=\"map\"")] private static partial Regex Current();

    [Fact]
    public async Task Copies_go_beside_it_in_its_own_area_and_are_sent_once()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var (yard, patio) = (await api.AreaAsync("Back yard"), await api.AreaAsync("Patio", 300, 300));
        await PlaceAsync(api, await api.BedAsync("In the way"), yard, 200, 55);
        var box = await api.BedAsync(also: new { name = "Small box", kind = "BED_KIND_RAISED", note = "Cracked", widthCm = 45, lengthCm = 45, placement = new { areaId = patio, xCm = 50, yCm = 50, turnDeg = 15 } });
        await api.PlantingAsync("Basil", box, 3, 30);
        var ask = new { count = 5, firstId = Guid.CreateVersion7().ToString() };
        await Task.WhenAll(api.AddAsync($"/potager/v1/beds/{box}:copy", ask), api.AddAsync($"/potager/v1/beds/{box}:copy", ask));
        var beds = (await api.ReadAsync("/potager/v1/garden")).All("beds");
        var more = beds.Where(b => ((string)b!["name"]!).StartsWith("Small box ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Small box 2", "Small box 3", "Small box 4", "Small box 5", "Small box 6"], more.Select(b => (string)b!["name"]!));
        Assert.All(more, b => Assert.Equal((patio, 15, 45, "BED_KIND_RAISED", 0, ""), (AreaOf(b!), (int)b!["placement"]!["turnDeg"]!, (int)b["widthCm"]!, (string)b["kind"]!, b.All("growing").Count, (string?)b["note"] ?? "")));
        Assert.Equal(6, more.Append(beds.First(b => (string)b!["id"]! == box)).Select(b => (string)b!["placement"]!.ToJsonString()).Distinct().Count());
        // Undone one at a time, the last first.
        var last = (await api.ReadAsync("/potager/v1/garden"))["lastMove"]!;
        Assert.Equal("Small box 6", (string)last["bedName"]!);
        await api.AddAsync($"/potager/v1/garden/moves/{last["id"]}:undo", new { });
        Assert.Equal(7 - 1, (await api.ReadAsync("/potager/v1/garden")).All("beds").Count);
        Assert.Equal(["count"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{box}:copy", new { count = 20, firstId = "" }, Ct)).RefusedAsync());
    }
}
