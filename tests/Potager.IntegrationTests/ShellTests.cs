using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Potager.Notifications;

namespace Potager.IntegrationTests;

/// <summary>The garden in what spans every part: Home, "Needs a look", search, phones and assistants.</summary>
public partial class ShellTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    [Theory, MemberData(nameof(Both))]
    public async Task Home_attention_and_search_have_the_gardens_share(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var api = await foyer.ApiAsync("parent");
        var planting = await api.PlantingAsync("Snow peas", await api.BedAsync("Trellis"), 80, -2);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("In the garden", await alex.GetStringAsync("/", Ct));
        var item = Assert.Single((await api.ReadAsync("/v1/attention")).All("items"), i => (string)i!["part"]! == "potager")!;
        Assert.Equal(("Pick snow peas", "/potager/harvests/new?planting=" + planting), ((string)item["title"]!, (string)item["path"]!));
        var hits = (await api.AddAsync("/v1/search", new { q = "snow" })).All("hits").Where(h => (string)h!["part"]! == "potager").Select(h => (string)h!["title"]!);
        Assert.Equal(["Trellis", "Snow peas"], hits);

        // Every page, for an adult and a child.
        using var robin = await foyer.SignInAsync("child-robin");
        var bed = (string)(await api.ReadAsync("/potager/v1/beds"))["beds"]![0]!["id"]!;
        var plant = await api.PlantAsync("Basil");
        foreach (var path in (string[])["garden", "jobs", "plants", "plants/" + plant, "harvests", "harvests/new?planting=" + planting, "plantings/" + planting])
        {
            Assert.Equal((path, HttpStatusCode.OK), (path, (await alex.GetAsync("/potager/" + path, Ct)).StatusCode));
            Assert.Equal((path, HttpStatusCode.OK), (path, (await robin.GetAsync("/potager/" + path, Ct)).StatusCode));
        }

        foreach (var path in (string[])["beds/new", "beds/" + bed + "/edit", "plants/new", "plantings/new"])
        {
            Assert.Equal((path, HttpStatusCode.OK), (path, (await alex.GetAsync("/potager/" + path, Ct)).StatusCode));
            Assert.NotEqual((path, HttpStatusCode.OK), (path, (await robin.GetAsync("/potager/" + path, Ct)).StatusCode));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync("/potager/plantings/" + Guid.NewGuid(), Ct)).StatusCode);
        // No form works without its token.
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.PostAsync("/potager/beds/delete", new FormUrlEncodedContent([new("id", bed)]), Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task The_offline_list_names_what_to_keep(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var (growing, done) = (await api.PlantingAsync("Beans", bed, 30, 30), await api.PlantingAsync("Basil", bed, 30, 30));
        await api.AddAsync($"/potager/v1/plantings/{done}:finish", new { outcome = "OUTCOME_WELL" });
        using var alex = await foyer.SignInAsync("alex");
        async Task<(string Url, string Stamp)> OnlyAsync()
        {
            var one = Assert.Single((await alex.ReadAsync("/potager/offline/data")).All("saves"), s => ((string)s!["url"]!).StartsWith("/potager/plantings/", StringComparison.Ordinal))!;
            Assert.Contains((await alex.ReadAsync("/potager/offline/data")).All("saves"), s => (string)s!["url"]! == "/potager/beds/" + bed);
            return ((string)one["url"]!, (string)one["stamp"]!);
        }

        var first = await OnlyAsync();
        Assert.Equal("/potager/plantings/" + growing, first.Url);
        Assert.Equal(first, await OnlyAsync());
        // Its page offers every bed, so another bed changes it.
        await api.BedAsync("Second");
        Assert.NotEqual(first.Stamp, (await OnlyAsync()).Stamp);

        await api.AddAsync("/potager/v1/seed-packets:add", new { packets = new[] { new { plantName = "Basil" } } });
        Assert.Single((await alex.ReadAsync("/potager/offline/data")).All("saves"), s => ((string)s!["url"]!).StartsWith("/potager/seeds/", StringComparison.Ordinal));

        // What every page needs is there to keep, and the worker has the garden's rules.
        foreach (var file in (string[])["worker.js", "waits.js", "map.js", "potager.css"]) Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/potager/_assets/" + file, Ct)).StatusCode);
        Assert.Contains("/potager/_assets/worker.js", await alex.GetStringAsync("/sw.js", Ct));
        using var nobody = foyer.NewBrowser();
        Assert.NotEqual(HttpStatusCode.OK, (await nobody.GetAsync("/potager/offline/data", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_will_be_ready_is_on_the_calendar(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var bed = await api.BedAsync("Trellis");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        string In(int days) => today.AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var peas = await api.PlantingAsync("Snow peas", bed, 80, 10);
        await api.PlantingAsync("Basil", bed, 100, 90);
        var ready = (string)(await api.ReadAsync("/potager/v1/plantings"))["plantings"]!.AsArray().Single(p => (string)p!["id"]! == peas)!["readyOn"]!;

        foreach (var who in (HttpClient[])[api, child])
        {
            var one = Assert.Single((await who.ReadAsync($"/v1/calendar?first_day={In(0)}&last_day={In(30)}")).All("entries"), e => (string)e!["part"]! == "potager")!;
            Assert.Equal(("Snow peas ready", "Trellis", ready, "/potager/plantings/" + peas), ((string)one["title"]!, (string)one["detail"]!, (string)one["firstDay"]!, (string)one["path"]!));
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Ready_is_said_once_on_its_day_and_not_early_or_long_after(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var api = await foyer.ApiAsync("parent");
        (await api.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N"), p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)) }, Ct)).EnsureSuccessStatusCode();
        // Just now, by the clock at home, so it's due whenever this runs.
        var now = DateTime.UtcNow.AddHours(10);
        await AtAsync(now);
        var bed = await api.BedAsync("Trellis");
        await api.PlantingAsync("Beans", bed, 60, 0);
        await api.PlantingAsync("Carrots", bed, 60, 5);
        await api.PlantingAsync("Basil", bed, 60, -20);
        Assert.Equal(1, await RunAsync());
        Assert.Equal(0, await RunAsync());
        Assert.Equal(("Beans: ready to pick", "In Trellis.", "/potager/jobs"), (foyer.Pushes.Sent.Single().Notice.Title, foyer.Pushes.Sent.Single().Notice.Body, foyer.Pushes.Sent.Single().Notice.Path));

        // Moving the reminder isn't another day.
        await AtAsync(now.AddMinutes(-3));
        Assert.Equal(0, await RunAsync());

        async Task AtAsync(DateTime time) =>
            (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "potager.ready", enabled = true, lead = new { daysBefore = 0, time = time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) } } } }, Ct)).EnsureSuccessStatusCode();

        async Task<int> RunAsync()
        {
            await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ReadyNotices>().RunOnceAsync(Ct);
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_assistant_looks_changes_and_asks_before_it_deletes(bool split)
    {
        await using var foyer = await Garden.StartAsync(services, split);
        using var person = await foyer.ApiAsync("parent");
        await person.ReadAsync("/v1/assistants");
        await using var helper = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(foyer.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await foyer.AssistantAsync("parent"), ownsHttpClient: true), cancellationToken: Ct);
        await CallAsync("ask_for_access", new() { ["part"] = "potager", ["change"] = true });
        await YesAsync();

        var bed = JsonNode.Parse(await CallAsync("add_bed", new() { ["name"] = "Herb pot", ["kind"] = "Pot", ["sun"] = "PartShade" }))!;
        var id = (string)bed["id"]!;
        Assert.Equal("SUN_PART", (string)bed["sun"]!);
        Assert.Contains("Every so often", await CallAsync("update_bed", new() { ["bedId"] = id, ["note"] = "Every so often" }));
        var plant = await person.PlantAsync("Basil");
        Assert.Contains("\"chosen\": true", await CallAsync("update_plant", new() { ["plantId"] = plant, ["chosen"] = true }));
        Assert.Contains("Herb pot", await CallAsync("what_to_plant"));
        var planting = (string)JsonNode.Parse(await CallAsync("add_planting", new() { ["plantId"] = plant, ["bedId"] = id }))!["id"]!;
        await CallAsync("update_planting", new() { ["plantingId"] = planting, ["readyOn"] = Garden.Day(0) });
        Assert.Contains("Pick basil", await CallAsync("needs_a_look"));
        Assert.Contains("Herb pot", await CallAsync("search_foyer", new() { ["words"] = "herb" }));
        var job = "harvest-" + planting;
        await CallAsync("tick_garden_job", new() { ["jobId"] = job });
        Assert.Contains("doneToday", await CallAsync("list_garden_jobs"));
        await CallAsync("untick_garden_job", new() { ["jobId"] = job });
        var harvest = JsonNode.Parse(await CallAsync("record_harvest", new() { ["amount"] = 2, ["unit"] = "Bunches", ["plantingId"] = planting }))!;

        // It's asked in the garden's words, about what's really there.
        await HeldAsync("delete_harvest", new() { ["harvestId"] = (string)harvest["id"]!, ["pickedOn"] = Garden.Day(0) }, $"Remove the harvest of “Basil” on {Garden.Day(0)}: 2 bunches, recorded by “Test”.");
        await CallAsync("finish_planting", new() { ["plantingId"] = planting, ["outcome"] = "Well" });
        await HeldAsync("delete_planting", new() { ["plantingId"] = planting }, $"Remove the planting of “Basil” in “Herb pot” from {Garden.Day(0)}, as if it never was.");
        await HeldAsync("delete_bed", new() { ["bedId"] = id }, "Remove “Herb pot” from the garden.");
        await HeldAsync("delete_plant", new() { ["plantId"] = plant }, "Remove “Basil” from the plants to choose from.");
        Assert.Empty((await person.ReadAsync("/potager/v1/beds")).All("beds"));

        async Task<string> CallAsync(string tool, Dictionary<string, object?>? with = null)
        {
            var result = await helper.CallToolAsync(tool, with, cancellationToken: Ct);
            var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
            Assert.False(result.IsError == true, $"{tool}: {text}");
            return text;
        }

        async Task<string> YesAsync()
        {
            var ask = (await person.ReadAsync("/v1/assistant-asks")).All("asks").Last()!;
            await person.AddAsync($"/v1/assistant-asks/{(string)ask["id"]!}:answer", new { yes = true, hours = 1 });
            return (string?)ask["says"] ?? "";
        }

        async Task HeldAsync(string tool, Dictionary<string, object?> with, string says)
        {
            var held = await CallAsync(tool, with);
            Assert.StartsWith("Held:", held);
            // With all it was given underneath.
            Assert.StartsWith(says + "\n", await YesAsync());
            Assert.Equal("Removed.", await CallAsync("check_on_call", new() { ["callId"] = CallId().Match(held).Groups[1].Value }));
        }
    }

    [GeneratedRegex("callId \"([^\"]+)\"")]
    private static partial Regex CallId();
}
