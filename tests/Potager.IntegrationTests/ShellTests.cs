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
        var second = await OnlyAsync();
        Assert.NotEqual(first.Stamp, second.Stamp);
        // Nor is it the same page with its times written another way.
        (await api.PutAsJsonAsync("/v1/settings/home.clock", new { value = "24" }, Ct)).EnsureSuccessStatusCode();
        // The part's own container asks what's new every two seconds.
        for (var i = 0; i < 40 && (await OnlyAsync()).Stamp == second.Stamp; i++) await Task.Delay(150, Ct);
        Assert.NotEqual(second.Stamp, (await OnlyAsync()).Stamp);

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
            using var home = foyer.InItsHome();
            await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ReadyNotices>().RunOnceAsync(Ct);
        }
    }

    /// <summary>Two boxes and one phone, at a time just gone by the clock at home. 4.8 mm evaporates a day and no rain falls.</summary>
    private async Task<(Arrangement Foyer, HttpClient Api, string[] Boxes)> WithBoxesAsync(bool split, params double[] filledDaysAgo) => await WithBoxesAsync(split, 0, filledDaysAgo);

    private async Task<(Arrangement Foyer, HttpClient Api, string[] Boxes)> WithBoxesAsync(bool split, int daysBefore, double[] filledDaysAgo)
    {
        var foyer = await Garden.StartAsync(services, split);
        foyer.Weather.Rain = 0;
        var api = await foyer.ApiAsync("parent");
        (await api.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N"), p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)) }, Ct)).EnsureSuccessStatusCode();
        var time = DateTime.UtcNow.AddHours(10).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "potager.fill", enabled = true, lead = new { daysBefore, time } } } }, Ct)).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.ReadAsync("/potager/v1/garden"))["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        var boxes = new List<string>();
        foreach (var (days, i) in filledDaysAgo.Select((d, i) => (d, i)))
        {
            boxes.Add(await api.BedAsync(also: new { name = $"Box {i + 1}", widthCm = 240, lengthCm = 120, reservoirLitres = 100 }));
            await api.PlantingAsync("Tomatoes", boxes[i], 100, 0);
            await api.AddAsync($"/potager/v1/beds/{boxes[i]}:fill", new { filledAt = DateTimeOffset.UtcNow.AddDays(-days).ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
        }

        return (foyer, api, [.. boxes]);
    }

    private static async Task<int> RemindAsync(Arrangement foyer, string before = "SELECT 1")
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(before);
        await command.ExecuteNonQueryAsync(Ct);
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FillNotices>().RunOnceAsync(Ct);
    }

    private static async Task<long> NoticesAsync(Arrangement foyer)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand("SELECT count(*) FROM home.notices WHERE part = 'potager'");
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<(string Title, string Key)[]> ListedAsync(HttpClient api) =>
        [.. (await api.ReadAsync("/v1/attention")).All("items").Where(i => ((string)i!["title"]!).StartsWith("Fill ", StringComparison.Ordinal)).Select(i => ((string)i!["title"]!, (string)i["key"]!))];

    private static async Task ClearAsync(HttpClient api) => (await api.PostAsJsonAsync("/v1/attention:clear", new { keys = (await ListedAsync(api)).Select(i => i.Key) }, Ct)).EnsureSuccessStatusCode();

    /// <summary>Told and waiting are one line. Cleared, it's back once when one has run out, and a fill takes what was told off everyone's list.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Boxes_to_fill_are_listed_once_and_again_when_one_runs_out(bool split)
    {
        var (foyer, api, boxes) = await WithBoxesAsync(split, 4.5, 4.5, 0.5);
        await using var _ = foyer;
        using var __ = api;
        // Phone or no phone.
        Assert.Equal(1, await RemindAsync(foyer, "DELETE FROM home.push_devices"));
        Assert.Empty(foyer.Pushes.Sent);
        Assert.Equal(1, await NoticesAsync(foyer));
        Assert.Equal("Fill Box 1 and Box 2", Assert.Single(await ListedAsync(api)).Title);
        await ClearAsync(api);
        Assert.Empty(await ListedAsync(api));
        Assert.Equal(0, await RemindAsync(foyer, NextMorning));
        Assert.Empty(await ListedAsync(api));

        Assert.Equal(1, await RemindAsync(foyer, $"UPDATE potager.fills SET filled_at = filled_at - interval '10 days' WHERE bed_id = '{boxes[0]}'"));
        Assert.Equal("Fill Box 1 and Box 2", Assert.Single(await ListedAsync(api)).Title);
        await ClearAsync(api);
        Assert.Empty(await ListedAsync(api));
        Assert.Equal(1, await NoticesAsync(foyer));

        await api.AddAsync($"/potager/v1/beds/{boxes[0]}:fill", new { });
        Assert.Equal(0, await NoticesAsync(foyer));
        Assert.Equal(1, await RemindAsync(foyer, NextMorning + $"; UPDATE potager.fills SET filled_at = filled_at - interval '20 days' WHERE bed_id = '{boxes[1]}'"));
        Assert.Equal("Fill Box 2", Assert.Single(await ListedAsync(api)).Title);
        await api.AddAsync($"/potager/v1/beds/{boxes[1]}:fill", new { });
        Assert.Equal(0, await NoticesAsync(foyer));
        Assert.Empty(await ListedAsync(api));
    }

    [Fact]
    public async Task A_box_low_in_the_afternoon_isnt_hidden_by_what_was_cleared_that_morning()
    {
        var (foyer, api, boxes) = await WithBoxesAsync(split: false, 4.5, 0.5);
        await using var _ = foyer;
        using var __ = api;
        Assert.Equal(1, await RemindAsync(foyer));
        Assert.Equal("Fill Box 1", Assert.Single(await ListedAsync(api)).Title);
        await ClearAsync(api);
        Assert.Empty(await ListedAsync(api));
        Assert.Equal(0, await RemindAsync(foyer, $"UPDATE potager.fills SET filled_at = filled_at - interval '4 days' WHERE bed_id = '{boxes[1]}'"));
        Assert.Equal("Fill Box 1 and Box 2", Assert.Single(await ListedAsync(api)).Title);
        // Nor is the next morning's notice.
        Assert.Equal(1, await RemindAsync(foyer, NextMorning));
        Assert.Equal("Fill Box 1 and Box 2", Assert.Single(await ListedAsync(api)).Title);
        await ClearAsync(api);
        Assert.Empty(await ListedAsync(api));
    }

    [Fact]
    public async Task Boxes_never_filled_are_one_line_and_no_notice()
    {
        await using var foyer = await Garden.StartAsync(services, split: false);
        using var api = await foyer.ApiAsync("parent");
        await api.ReadAsync("/v1/assistants");
        async Task<List<string>> KeysAsync() => [.. (await api.ReadAsync("/v1/attention")).All("items").Where(i => (string)i!["title"]! is "Say when you filled your wicking boxes" or "Say when you filled Box 1").Select(i => (string)i!["key"]!)];
        async Task BoxAsync(int n) => await api.BedAsync(also: new { name = $"Box {n}", widthCm = 47, lengthCm = 47, reservoirLitres = 18 });
        await BoxAsync(1);
        await BoxAsync(2);
        (await api.PostAsJsonAsync("/v1/attention:clear", new { keys = new[] { Assert.Single(await KeysAsync()) } }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty(await KeysAsync());
        await BoxAsync(3);
        Assert.Single(await KeysAsync());
        Assert.Equal(0, await RemindAsync(foyer));
        Assert.Equal(0, await NoticesAsync(foyer));
        var job = Assert.Single((await api.ReadAsync("/potager/v1/jobs")).All("jobs"))!;
        await api.AddAsync($"/potager/v1/jobs/{job["id"]}:done", new { });
        Assert.Empty(await KeysAsync());
    }

    [Fact]
    public async Task Told_ahead_and_cleared_a_box_is_still_listed_when_it_needs_filling()
    {
        var (foyer, api, _) = await WithBoxesAsync(split: false, 5, [1]);
        await using var __ = foyer;
        using var ___ = api;
        Assert.Equal(1, await RemindAsync(foyer));
        Assert.Equal("Fill Box 1", Assert.Single(await ListedAsync(api)).Title);
        await ClearAsync(api);
        Assert.Empty(await ListedAsync(api));
        await RemindAsync(foyer, "UPDATE potager.fills SET filled_at = filled_at - interval '3.5 days'");
        Assert.Equal("Fill Box 1", Assert.Single(await ListedAsync(api)).Title);
    }

    private const string NextMorning = "DELETE FROM home.notifications_sent";

    [Theory, MemberData(nameof(Both))]
    public async Task Filling_is_said_once_a_morning_and_again_only_when_empty(bool split)
    {
        // Low, low, and nowhere near it.
        var (foyer, api, boxes) = await WithBoxesAsync(split, 4.5, 4.5, 0.5);
        await using var _ = foyer;
        using var __ = api;
        Assert.Equal(1, await RemindAsync(foyer));
        var sent = Assert.Single(foyer.Pushes.Sent).Notice;
        Assert.Equal(("Fill Box 1 and Box 2", "/potager/jobs"), (sent.Title, sent.Path));
        Assert.Equal(0, await RemindAsync(foyer));
        // Said already, and no worse.
        Assert.Equal(0, await RemindAsync(foyer, NextMorning));
        // One has run out since.
        Assert.Equal(1, await RemindAsync(foyer, $"UPDATE potager.fills SET filled_at = filled_at - interval '10 days' WHERE bed_id = '{boxes[0]}'"));
        Assert.Contains("Box 1: probably empty", foyer.Pushes.Sent.Last().Notice.Body, StringComparison.Ordinal);
        Assert.Equal(0, await RemindAsync(foyer, NextMorning));
    }

    [Theory]
    // Nearly full: three quarters is low again in under three days, which before 3 am is a day too soon.
    [InlineData("INSERT INTO potager.fills (id, bed_id, filled_at, found, only_looked, factor_before, factor_after) SELECT gen_random_uuid(), id, now(), 3, true, 1.2, 1.2 FROM potager.beds")]
    [InlineData("UPDATE home.weather_days SET rain_mm = 60 WHERE day = (now() AT TIME ZONE 'Australia/Brisbane')::date - 1")]
    public async Task Low_well_above_and_low_again_is_said_again(string better)
    {
        var (foyer, api, _) = await WithBoxesAsync(split: false, 4.5);
        await using var __ = foyer;
        using var ___ = api;
        Assert.Equal(1, await RemindAsync(foyer));
        // By its float, or by the rain, there's plenty in it. Nothing's said of that.
        Assert.Equal(1, await NoticesAsync(foyer));
        Assert.Equal(0, await RemindAsync(foyer, better));
        Assert.Equal(0, await NoticesAsync(foyer));
        Assert.Empty(await ListedAsync(api));
        // Low as it was before, another morning.
        Assert.Equal(1, await RemindAsync(foyer, NextMorning + "; DELETE FROM potager.fills WHERE only_looked; UPDATE home.weather_days SET rain_mm = 0"));
    }

    [Fact]
    public async Task A_fill_ends_the_reminder()
    {
        var (foyer, api, boxes) = await WithBoxesAsync(split: false, 12);
        await using var _ = foyer;
        using var __ = api;
        await api.AddAsync($"/potager/v1/beds/{boxes[0]}:fill", new { found = "FOUND_EMPTY" });
        Assert.Equal(0, await RemindAsync(foyer));
        Assert.Empty(foyer.Pushes.Sent);
        // And the next time it's empty is said as if it were the first.
        Assert.Equal(1, await RemindAsync(foyer, "UPDATE potager.fills SET filled_at = filled_at - interval '12 days'"));
        Assert.Equal(("Fill Box 1", "/potager/beds/" + boxes[0]), (foyer.Pushes.Sent.Single().Notice.Title, foyer.Pushes.Sent.Single().Notice.Path));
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
        Assert.Contains("\"ready\": true", await CallAsync("list_plantings"));
        var copper = (string)JsonNode.Parse(await CallAsync("add_spray_product", new() { ["name"] = "Copper", ["daysBeforePicking"] = 1 }))!["id"]!;
        var spray = JsonNode.Parse(await CallAsync("record_spray", new() { ["productId"] = copper, ["bedIds"] = new[] { id } }))!;
        Assert.StartsWith("No picking until ", (string)spray["noPicking"]!, StringComparison.Ordinal);
        Assert.Contains("Basil, Herb pot", await CallAsync("list_sprays"));
        foreach (var tool in (string[])["list_plantings", "list_beds", "get_garden_map"]) Assert.DoesNotContain("\"ready\": true", await CallAsync(tool));
        await HeldAsync("remove_spray", new() { ["sprayId"] = (string)spray["id"]! }, $"Remove the spraying of “Copper” on “Herb pot” at {DateTimeOffset.Parse((string)spray["sprayedAt"]!, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime:yyyy-MM-dd HH:mm} UTC. Its warning about picking goes too.");
        var wait = (string)JsonNode.Parse(await CallAsync("tell_me_when_to_spray"))!["id"]!;
        await CallAsync("stop_waiting_to_spray", new() { ["waitId"] = wait });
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
