using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Potager.Contracts.Garden.V1;

namespace Potager.IntegrationTests;

public class GardenApiTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_garden_starts_with_plants_and_nobodys_list()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var plants = (await api.ReadAsync("/potager/v1/plants")).All("plants");
        Assert.Equal(22, plants.Count);
        Assert.All(plants, p =>
        {
            Assert.False((bool)p!["chosen"]!);
            Assert.False(string.IsNullOrEmpty((string)p["source"]!));
            Assert.True((int)p["daysFrom"]! is 0 or (>= 40 and <= 200));
        });
        // How long seed keeps, where a source says.
        Assert.Equal(15, plants.Count(p => (int)p!["seedKeepsYears"]! > 0));
        Assert.Equal((3, 0), ((int)plants.Single(p => (string)p!["name"]! == "Beans")!["seedKeepsYears"]!, (int)plants.Single(p => (string)p!["name"]! == "Basil")!["seedKeepsYears"]!));
        var tomatoes = plants.Single(p => (string)p!["name"]! == "Tomatoes")!;
        // The factsheet says all year for the subtropics, and it wins.
        Assert.Equal((1, 12), ((int)tomatoes["sowFrom"]!, (int)tomatoes["sowTo"]!));
        Assert.Empty((await api.ReadAsync("/potager/v1/jobs")).All("jobs"));
    }

    [Fact]
    public async Task From_a_bed_to_a_planting_to_finished()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync(also: new { name = " Back  fence ", kind = "BED_KIND_POT", size = "40 cm", sun = "SUN_PART", waterEveryDays = 2 });
        Assert.Equal(["name"], await (await api.PostAsJsonAsync("/potager/v1/beds", new { name = "back FENCE" }, Ct)).RefusedAsync());
        Assert.Equal(["name", "water_every_days", "feed_every_weeks"], await (await api.PostAsJsonAsync("/potager/v1/beds", new { name = " ", waterEveryDays = 61, feedEveryWeeks = -1 }, Ct)).RefusedAsync());

        var free = (await api.ReadAsync("/potager/v1/planting-guide")).All("freeBeds");
        Assert.Equal("Back fence", (string)Assert.Single(free)!["name"]!);

        // Ready when its plant says, unless they say.
        var lettuce = await api.PlantAsync("Lettuce");
        var planting = await api.AddAsync("/potager/v1/plantings", new { plantId = lettuce, bedId = bed, startedOn = Garden.Day(-10) });
        Assert.Equal((Garden.Day(46), "START_TRAY", false), ((string)planting["readyOn"]!, (string)planting["start"]!, (bool)planting["ready"]!));
        Assert.Empty((await api.ReadAsync("/potager/v1/planting-guide")).All("freeBeds"));
        Assert.Equal("Lettuce", (string)(await api.ReadAsync("/potager/v1/beds"))["beds"]![0]!["growing"]![0]!["plantName"]!);

        // What the calendar will ask: expected ready between two days.
        Assert.Single((await api.ReadAsync($"/potager/v1/plantings?growing=true&ready_from={Garden.Day(46)}&ready_to={Garden.Day(46)}")).All("plantings"));
        Assert.Empty((await api.ReadAsync($"/potager/v1/plantings?ready_from={Garden.Day(47)}")).All("plantings"));
        Assert.Empty((await api.ReadAsync($"/potager/v1/plantings?ready_to={Garden.Day(45)}")).All("plantings"));

        Assert.Equal(["plant_id", "started_on", "ready_on"], await (await api.PostAsJsonAsync("/potager/v1/plantings", new { bedId = bed, startedOn = Garden.Day(1), readyOn = Garden.Day(0) }, Ct)).RefusedAsync());
        Assert.Equal(["bed_id"], await (await api.PostAsJsonAsync("/potager/v1/plantings", new { plantId = lettuce }, Ct)).RefusedAsync());

        // A bed in use and a plant with a history stay.
        Assert.Equal(["id"], await (await api.DeleteAsync("/potager/v1/beds/" + bed, Ct)).RefusedAsync());
        Assert.Equal(["id"], await (await api.DeleteAsync("/potager/v1/plants/" + lettuce, Ct)).RefusedAsync());

        var id = (string)planting["id"]!;
        Assert.Equal(["outcome"], await (await api.PostAsJsonAsync($"/potager/v1/plantings/{id}:finish", new { }, Ct)).RefusedAsync());
        var done = await api.AddAsync($"/potager/v1/plantings/{id}:finish", new { outcome = "OUTCOME_SO_SO", note = "Bolted" });
        Assert.Equal((Garden.Day(0), "Bolted"), ((string)done["finishedOn"]!, (string)done["note"]!));
        Assert.Empty((await api.ReadAsync("/potager/v1/plantings?growing=true")).All("plantings"));

        // Now the bed can go, and what grew there is still known.
        (await api.DeleteAsync("/potager/v1/beds/" + bed, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("", (string)Assert.Single((await api.ReadAsync("/potager/v1/plantings")).All("plantings"))!["bedId"]!);
        (await api.DeleteAsync("/potager/v1/plants/" + await api.PlantAsync("Mint"), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await api.DeleteAsync("/potager/v1/plants/" + Guid.NewGuid(), Ct)).StatusCode);
    }

    [Fact]
    public async Task Jobs_come_up_are_ticked_off_by_someone_and_taken_back()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        // Signing in is what makes someone known.
        using var robin = await foyer.SignInAsync("child-robin");
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var bed = await api.BedAsync(also: new { name = "Big pot", waterEveryDays = 1 });
        await api.PlantingAsync("Tomatoes", bed, 90, -1);
        var jobs = (await api.ReadAsync("/potager/v1/jobs")).All("jobs");
        Assert.Equal(["Pick tomatoes", "Water Big pot"], jobs.Select(j => (string)j!["title"]!));

        var water = (string)jobs[1]!["id"]!;
        await child.AddAsync($"/potager/v1/jobs/{water}:done", new { });
        await child.AddAsync($"/potager/v1/jobs/{water}:done", new { });
        var after = await api.ReadAsync("/potager/v1/jobs");
        Assert.Single(after.All("jobs"));
        Assert.Equal("Test", ((string)Assert.Single(after.All("doneToday"))!["doneBy"]!).Split(' ')[0]);
        await child.AddAsync($"/potager/v1/jobs/{water}:undo", new { });
        Assert.Equal(2, (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Count);
        Assert.Equal(HttpStatusCode.NotFound, (await child.PostAsJsonAsync($"/potager/v1/jobs/water-{Guid.NewGuid()}:done", new { }, Ct)).StatusCode);

        // Picking some is the same as ticking it off.
        await child.AddAsync("/potager/v1/harvests", new { harvest = new { plantingId = (string)jobs[0]!["aboutId"]!, amount = 500, unit = "HARVEST_UNIT_GRAM" } });
        Assert.DoesNotContain((await api.ReadAsync("/potager/v1/jobs")).All("jobs"), j => (string)j!["title"]! == "Pick tomatoes");
    }

    [Fact]
    public async Task A_seasons_harvests_add_up_and_belong_to_who_picked_them()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        foreach (var who in new[] { api, child }) await who.ReadAsync("/v1/assistants");
        var zucchini = await api.PlantAsync("Zucchini");
        await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = zucchini, amount = 700, unit = "HARVEST_UNIT_GRAM" } });
        var theirs = (await child.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = zucchini, amount = 0.8, unit = "HARVEST_UNIT_KILOGRAM" } }))["harvest"]!;
        Assert.StartsWith("Test", (string)theirs["pickedBy"]!);

        var season = await child.ReadAsync("/potager/v1/harvests");
        Assert.Equal((1.5, "HARVEST_UNIT_KILOGRAM"), ((double)season["totals"]![0]!["amount"]!, (string)season["totals"]![0]!["unit"]!));
        Assert.Equal([true, false], season.All("harvests").Select(h => (bool)h!["mayDelete"]!));
        // No Mise here: nothing is said of a pantry.
        Assert.Equal("PANTRY_UNSPECIFIED", (string)season["pantry"]!);
        Assert.Empty((await child.ReadAsync($"/potager/v1/harvests?on={Garden.Day(-200)}")).All("harvests"));

        var adults = (string)season.All("harvests")[1]!["id"]!;
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync("/potager/v1/harvests/" + adults, Ct)).StatusCode);
        (await child.DeleteAsync("/potager/v1/harvests/" + (string)theirs["id"]!, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["plant_id", "picked_on", "amount", "unit"], await (await child.PostAsJsonAsync("/potager/v1/harvests", new { harvest = new { pickedOn = Garden.Day(1), amount = -1 } }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task Children_tick_and_pick_and_an_adult_can_change_that()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var bed = await api.BedAsync();
        var plant = await api.PlantAsync("Basil");
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Post, "beds"), (HttpMethod.Put, "beds/" + bed), (HttpMethod.Delete, "beds/" + bed), (HttpMethod.Post, "plants"), (HttpMethod.Put, "plants/" + plant), (HttpMethod.Delete, "plants/" + plant),
            (HttpMethod.Post, "plantings"), (HttpMethod.Put, "plantings/" + bed), (HttpMethod.Delete, "plantings/" + bed), (HttpMethod.Post, $"plantings/{bed}:finish"), (HttpMethod.Post, "areas"), (HttpMethod.Put, "areas/" + bed), (HttpMethod.Delete, "areas/" + bed), (HttpMethod.Post, $"beds/{bed}:place"), (HttpMethod.Post, $"garden/moves/{bed}:undo"),
        })
        {
            using var ask = new HttpRequestMessage(method, "/potager/v1/" + path) { Content = method == HttpMethod.Delete ? null : JsonContent.Create(new { name = "x" }) };
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await child.SendAsync(ask, Ct)).StatusCode));
        }

        foreach (var path in (string[])["beds", "beds/" + bed, "garden", "plants", "planting-guide", "plantings", "jobs", "harvests"]) Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/potager/v1/" + path, Ct)).StatusCode);

        // Taken from one child, on their page.
        var id = (string)(await api.ReadAsync("/v1/people")).All("people").First(p => ((string)p!["role"]!).EndsWith("CHILD", StringComparison.Ordinal))!["id"]!;
        (await api.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["potager.harvests"] = false } }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/potager/v1/harvests", new { harvest = new { plantId = plant, amount = 1, unit = "HARVEST_UNIT_BUNCH" } }, Ct)).StatusCode);

        using var nobody = foyer.NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/potager/v1/beds", Ct)).StatusCode);
    }

    [Fact]
    public async Task Every_route_is_generated_and_no_page_reaches_past_the_api()
    {
        Assert.Empty(ApiOnly.Offenders(typeof(PotagerModule).Assembly));
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        var byHand = foyer.Front.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/potager/v1", StringComparison.Ordinal) == true && e.Metadata.GetMetadata<Grpc.AspNetCore.Server.GrpcMethodMetadata>() is null).Select(e => e.RoutePattern.RawText);
        Assert.Empty(byHand);
    }

    /// <summary>An assistant can do what the app can, but for putting things in Mise's pantry, for which it has Mise's own tool.</summary>
    [Fact]
    public void Everything_the_api_does_has_a_tool()
    {
        var rpcs = new[] { BedsReflection.Descriptor, SupportsReflection.Descriptor, SprayReflection.Descriptor, GardenReflection.Descriptor, PlantsReflection.Descriptor, PlantingsReflection.Descriptor, JobsReflection.Descriptor, HarvestsReflection.Descriptor, SeedsReflection.Descriptor, WickingReflection.Descriptor, GroundsReflection.Descriptor, ChoresReflection.Descriptor }.SelectMany(f => f.Services).SelectMany(s => s.Methods).Select(m => m.Name).ToList();
        var covered = typeof(PotagerModule).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttribute<RpcAttribute>()?.Names ?? []).ToHashSet();
        Assert.Equal(["PutHarvestInPantry"], rpcs.Except(covered));
        Assert.Empty(covered.Except(rpcs));
        // What deletes asks first.
        Assert.All(typeof(PotagerModule).Assembly.GetTypes().SelectMany(t => t.GetMethods()).Where(m => m.GetCustomAttribute<RpcAttribute>()?.Names.Any(n => n.StartsWith("Delete", StringComparison.Ordinal)) == true), m => Assert.NotNull(m.GetCustomAttribute<AsksFirstAttribute>()));
    }
}
