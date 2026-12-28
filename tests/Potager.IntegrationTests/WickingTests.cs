using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Npgsql;

namespace Potager.IntegrationTests;

/// <summary>Boxes that hold water underneath. The weather is invented: 4.8 mm evaporates a day, and it's dry unless a test says otherwise.</summary>
public sealed partial class WickingTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string Ago(double days) => DateTimeOffset.UtcNow.AddDays(-days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
    [GeneratedRegex("<form[^>]*action=\"([^\"]*)\".*?</form>", RegexOptions.Singleline)] private static partial Regex Forms();
    [GeneratedRegex("<input[^>]* name=\"([^\"]*)\"(?: value=\"([^\"]*)\")?")] private static partial Regex Hidden();

    /// <summary>A garden with its weather, and a box of 100 litres and 2.4 by 1.2 m full of grown tomatoes, which use about 17 litres a day.</summary>
    private async Task<(Arrangement Foyer, HttpClient Api, string Box)> StartAsync()
    {
        var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        foyer.Weather.Rain = 0;
        var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.ReadAsync("/potager/v1/garden"))["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        var box = await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120, reservoirLitres = 100, waterEveryDays = 1 });
        await api.PlantingAsync("Tomatoes", box, 100, 0);
        return (foyer, api, box);
    }

    private static async Task<JsonNode> WaterAsync(HttpClient api) => Assert.Single((await api.ReadAsync("/potager/v1/boxes")).All("boxes"))!;
    private static Task<JsonNode> FillAsync(HttpClient api, string box, object body) => api.AddAsync($"/potager/v1/beds/{box}:fill", body);

    /// <summary>One of a page's one-tap forms, by a word in it, and what it would send.</summary>
    private static (string Action, Dictionary<string, string> Fields) Form(string page, string has)
    {
        var form = Forms().Matches(page).First(f => f.Value.Contains(has, StringComparison.Ordinal));
        return (form.Groups[1].Value, Hidden().Matches(form.Value).ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value)));
    }

    private static async Task<string> SendAsync(HttpClient browser, (string Action, Dictionary<string, string> Fields) form, bool later = false)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Post, form.Action) { Content = new FormUrlEncodedContent(form.Fields) };
        if (later) ask.Headers.Add("X-Foyer-Change", Guid.NewGuid().ToString());
        using var answer = await browser.SendAsync(ask, Ct);
        Assert.True(answer.StatusCode == HttpStatusCode.Redirect, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync(Ct)}");
        return Uri.UnescapeDataString(answer.Headers.Location!.ToString());
    }

    [Fact]
    public async Task One_tap_records_a_fill_as_whoever_tapped()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var before = await WaterAsync(api);
        Assert.Equal((false, "Tell us when you fill it, and we'll work out when it needs it next."), ((bool)before["known"]!, (string)before["says"]!));
        using var robin = await foyer.SignInAsync("child-robin");
        var page = await robin.GetStringAsync("/potager/beds/" + box, Ct);
        Assert.Contains("I've filled it. It was:", WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        Assert.Equal("/potager/beds/" + box, await SendAsync(robin, Form(page, "Nearly full")));
        var water = await WaterAsync(api);
        Assert.Equal((true, 1, "about full"), ((bool)water["known"]!, (double)water["fractionLeft"]!, (string)water["about"]!));
        Assert.Contains("An estimate", (string)water["says"]!, StringComparison.Ordinal);
        Assert.Contains("Open-Meteo", (string)water["credit"]!, StringComparison.Ordinal);
        page = await robin.GetStringAsync("/potager/beds/" + box, Ct);
        Assert.Contains($"Filled today by {(string)water["lastFilledBy"]!}", page, StringComparison.Ordinal);
        Assert.NotEmpty((string)water["lastFilledBy"]!);
        // Someone else's isn't a child's to remove; their own is.
        Assert.Contains("/potager/fills/delete", page, StringComparison.Ordinal);
        await FillAsync(api, box, new { });
        Assert.Single(Forms().Matches(await robin.GetStringAsync("/potager/beds/" + box, Ct)), f => f.Value.Contains("/potager/fills/delete", StringComparison.Ordinal));
        using var child = await foyer.ApiAsync("child");
        var fills = (await child.ReadAsync($"/potager/v1/beds/{box}/fills")).All("fills");
        Assert.Equal(2, fills.Count);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync("/potager/v1/fills/" + fills[1]!["id"], Ct)).StatusCode);
    }

    [Fact]
    public async Task A_child_may_fill_and_not_resize_the_box()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        using var child = await foyer.ApiAsync("child");
        await FillAsync(child, box, new { });
        var bed = (await child.ReadAsync("/potager/v1/beds/" + box))["bed"]!;
        bed["reservoirLitres"] = 50;
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync("/potager/v1/beds/" + box, bed, Ct)).StatusCode);
        async Task RefusedAsync(object body) => Assert.Equal(["reservoir_litres"], await (await api.PostAsJsonAsync("/potager/v1/beds", body, Ct)).RefusedAsync());
        await RefusedAsync(new { name = "Lemon", kind = "BED_KIND_TREE", reservoirLitres = 50 });
        await RefusedAsync(new { name = "Thimble", reservoirLitres = 2 });
        // An ordinary bed isn't filled.
        Assert.Equal(["bed_id"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{await api.BedAsync()}:fill", new { }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task The_same_fill_sent_twice_is_one()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var fill = new { id = Guid.NewGuid(), found = "FOUND_EMPTY" };
        await Task.WhenAll(FillAsync(api, box, fill), FillAsync(api, box, fill), FillAsync(api, box, fill));
        Assert.Single((await api.ReadAsync($"/potager/v1/beds/{box}/fills")).All("fills"));
        var other = await api.BedAsync(also: new { name = "Box 2", reservoirLitres = 50 });
        Assert.Equal(["id"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{other}:fill", fill, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task A_fill_tapped_offline_keeps_its_own_time()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        using var alex = await foyer.SignInAsync("alex");
        var page = await alex.GetStringAsync("/potager/beds/" + box, Ct);
        var (tapped, form) = (Ago(0.2), Form(page, "About half"));
        form.Fields["at"] = tapped;
        await SendAsync(alex, form, later: true);
        await SendAsync(alex, form, later: true);
        Assert.Equal(tapped, (string)(await WaterAsync(api))["lastFilledAt"]!);
        // One from before that is history, and says so; and sent at once, a phone's clock isn't asked.
        var old = Form(page, "Empty");
        old.Fields["at"] = Ago(1);
        Assert.Equal($"/potager/beds/{box}?error=Box 1 has been filled since.", await SendAsync(alex, old, later: true));
        await SendAsync(alex, old);
        Assert.NotEqual(tapped, (string)(await WaterAsync(api))["lastFilledAt"]!);
        Assert.Equal(["filled_at"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{box}:fill", new { filledAt = Ago(-1) }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task What_its_float_shows_corrects_the_estimate_with_a_fill_or_without()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await FillAsync(api, box, new { filledAt = Ago(4) });
        // Three words and no float, unless it's said to have one.
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.DoesNotContain("/float\"", await robin.GetStringAsync("/potager/beds/" + box, Ct), StringComparison.Ordinal);
        Assert.Equal(["only_looked"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{box}:fill", new { found = "FOUND_QUARTER", onlyLooked = true }, Ct)).RefusedAsync());
        var bed = (await api.ReadAsync("/potager/v1/beds/" + box))["bed"]!;
        Assert.False((bool)bed["hasFloat"]!);
        bed["hasFloat"] = true;
        (await api.PutAsJsonAsync("/potager/v1/beds/" + box, bed, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["found"], await (await api.PostAsJsonAsync($"/potager/v1/beds/{box}:fill", new { onlyLooked = true }, Ct)).RefusedAsync());

        // Fuller than we thought: one tap, by a child, and nothing was added.
        var page = WebUtility.HtmlDecode(await robin.GetStringAsync("/potager/beds/" + box, Ct));
        Assert.Equal("/potager/beds/" + box, await SendAsync(robin, Form(page, "Box 1's float shows half")));
        var water = await WaterAsync(api);
        Assert.InRange((double)water["fractionLeft"]!, 0.49, 0.5);
        Assert.Equal(("FOUND_ABOUT_HALF", true), ((string)water["lastShowed"]!, (double)water["factor"]! < 1.2));
        Assert.Contains("The float showed half today", await robin.GetStringAsync("/potager/beds/" + box, Ct), StringComparison.Ordinal);
        Assert.StartsWith(Ago(4)[..10], (string)water["lastFilledAt"]!, StringComparison.Ordinal);

        // With a fill it's full, whatever the float showed before.
        await SendAsync(robin, Form(page, "Filled Box 1. Its float showed a quarter"));
        water = await WaterAsync(api);
        Assert.InRange((double)water["fractionLeft"]!, 0.99, 1);
        Assert.Equal("", (string)water["lastLookedAt"]!);
        var fills = (await api.ReadAsync($"/potager/v1/beds/{box}/fills")).All("fills");
        Assert.Equal([("FOUND_QUARTER", false), ("FOUND_ABOUT_HALF", true), ("FOUND_UNSPECIFIED", false)], fills.Select(f => ((string)f!["found"]!, (bool)f["onlyLooked"]!)));

        // Copied, it has one too, and what it holds; not its fills.
        var more = (await api.AddAsync($"/potager/v1/beds/{box}:copy", new { count = 2, firstId = "" })).All("beds");
        Assert.Equal([("Box 2", 100, true), ("Box 3", 100, true)], more.Select(b => ((string)b!["name"]!, (int)b["reservoirLitres"]!, (bool)b["hasFloat"]!)));
        Assert.Empty((await api.ReadAsync($"/potager/v1/beds/{more[0]!["id"]}/fills")).All("fills"));
    }

    [Fact]
    public async Task Deleting_the_latest_fill_puts_the_factor_back()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await FillAsync(api, box, new { filledAt = Ago(4) });
        var taught = (await FillAsync(api, box, new { found = "FOUND_EMPTY" }))["fill"]!;
        Assert.InRange((double)taught["expectedLeft"]!, 0.15, 0.45);
        Assert.Equal(1.2, (double)taught["factorBefore"]!);
        Assert.InRange((double)taught["factorAfter"]!, 1.25, 1.7);
        Assert.Equal((double)taught["factorAfter"]!, (double)(await WaterAsync(api))["factor"]!);
        (await api.DeleteAsync("/potager/v1/fills/" + taught["id"], Ct)).EnsureSuccessStatusCode();
        var water = await WaterAsync(api);
        Assert.Equal(1.2, (double)water["factor"]!);
        Assert.InRange((double)water["fractionLeft"]!, 0.15, 0.45);
    }

    [Fact]
    public async Task A_wicking_box_has_a_fill_job_and_no_watering_job()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        async Task<JsonNode[]> JobsAsync(HttpClient who, string list = "jobs") => [.. (await who.ReadAsync("/potager/v1/jobs")).All(list).Where(j => (string)j!["aboutId"]! == box).Select(j => j!)];
        // Until there's an estimate it's watered as it was, and asked about.
        Assert.Equal(["JOB_KIND_FIRST_FILL", "JOB_KIND_WATER"], (await JobsAsync(api)).Select(j => (string)j["kind"]!).Order(StringComparer.Ordinal));
        await FillAsync(api, box, new { filledAt = Ago(9) });
        var job = Assert.Single(await JobsAsync(api));
        Assert.Equal(("Fill Box 1", "Probably empty, by our estimate", true), ((string)job["title"]!, (string)job["detail"]!, (bool)job["pressing"]!));
        Assert.Contains("MARK_NEEDS_FILLING", (await api.ReadAsync("/potager/v1/garden")).All("beds")[0]!.All("marks").Select(m => (string)m!));
        Assert.Contains("Fill Box 1", (await api.ReadAsync("/v1/attention")).ToString(), StringComparison.Ordinal);

        // Ticked, it's filled; and only whoever did, or an adult, takes it back.
        await api.AddAsync($"/potager/v1/jobs/{job["id"]}:done", new { });
        await api.AddAsync($"/potager/v1/jobs/{job["id"]}:done", new { });
        Assert.Empty(await JobsAsync(api));
        Assert.Equal(2, (await api.ReadAsync($"/potager/v1/beds/{box}/fills")).All("fills").Count);
        using var child = await foyer.ApiAsync("child");
        Assert.True((bool)Assert.Single(await JobsAsync(api, "doneToday"))["mayUndo"]!);
        await api.AddAsync($"/potager/v1/jobs/{job["id"]}:undo", new { });
        Assert.Single(await JobsAsync(api));

        // From the page, by its own button.
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Equal("/potager/jobs", await SendAsync(robin, Form(await robin.GetStringAsync("/potager/jobs", Ct), "Filled: Fill Box 1")));
        Assert.Empty(await JobsAsync(api));
        Assert.False((bool)Assert.Single(await JobsAsync(child, "doneToday"))["mayUndo"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync($"/potager/v1/jobs/{job["id"]}:undo", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Nine_boxes_never_filled_are_one_job_and_one_tap()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        await api.ReadAsync("/v1/assistants");
        for (var n = 1; n <= 9; n++) await api.BedAsync(also: new { name = $"Box {n}", widthCm = 47, lengthCm = 47, reservoirLitres = 18 });
        var job = Assert.Single((await api.ReadAsync("/potager/v1/jobs")).All("jobs"))!;
        Assert.Equal("Say when you filled your wicking boxes", (string)job["title"]!);
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Equal("/potager/jobs", await SendAsync(robin, Form(await robin.GetStringAsync("/potager/jobs", Ct), "Filled today: Say when")));
        var after = await api.ReadAsync("/potager/v1/jobs");
        Assert.Empty(after.All("jobs"));
        Assert.Equal(9, after.All("doneToday").Count);
        await api.AddAsync($"/potager/v1/jobs/{job["id"]}:done", new { });
        Assert.Single((await api.ReadAsync($"/potager/v1/beds/{job["aboutId"]}/fills")).All("fills"));
    }

    [Fact]
    public async Task Reading_a_float_is_no_fill_job_done_and_undo_leaves_it()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        var bed = (await api.ReadAsync("/potager/v1/beds/" + box))["bed"]!;
        bed["hasFloat"] = true;
        (await api.PutAsJsonAsync("/potager/v1/beds/" + box, bed, Ct)).EnsureSuccessStatusCode();
        await FillAsync(api, box, new { found = "FOUND_ABOUT_HALF", onlyLooked = true });
        async Task<int> DoneAsync() => (await api.ReadAsync("/potager/v1/jobs")).All("doneToday").Count;
        Assert.Equal(0, await DoneAsync());
        await FillAsync(api, box, new { });
        await FillAsync(api, box, new { found = "FOUND_FULL", onlyLooked = true });
        Assert.Equal(1, await DoneAsync());
        await api.AddAsync($"/potager/v1/jobs/fill-{box}:undo", new { });
        Assert.Equal(0, await DoneAsync());
        Assert.Equal([true, true], (await api.ReadAsync($"/potager/v1/beds/{box}/fills")).All("fills").Select(f => (bool)f!["onlyLooked"]!));
    }

    [Fact]
    public async Task Undoing_a_box_just_drawn_leaves_one_thats_been_filled()
    {
        var (foyer, api, _) = await StartAsync();
        await using var __ = foyer;
        using var ___ = api;
        var area = await api.AreaAsync("Garden");
        var box = await api.BedAsync(also: new { name = "Box 2", widthCm = 47, lengthCm = 47, reservoirLitres = 18, placement = new { areaId = area, xCm = 200, yCm = 200 } });
        await FillAsync(api, box, new { });
        var drawn = (string)(await api.ReadAsync("/potager/v1/garden"))["lastMove"]!["id"]!;
        Assert.Equal(["id"], await (await api.PostAsJsonAsync($"/potager/v1/garden/moves/{drawn}:undo", new { }, Ct)).RefusedAsync());
        Assert.Single((await api.ReadAsync($"/potager/v1/beds/{box}/fills")).All("fills"));
    }

    [Fact]
    public async Task Old_weather_makes_the_estimate_say_so()
    {
        var (foyer, api, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await FillAsync(api, box, new { filledAt = Ago(2) });
        Assert.False((bool)(await WaterAsync(api))["weatherStale"]!);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var older = data.CreateCommand("UPDATE home.weather_place SET last_ok_at = now() - interval '7 hours 5 minutes', hours_at = now() - interval '7 hours 5 minutes'");
        await older.ExecuteNonQueryAsync(Ct);
        var water = await WaterAsync(api);
        Assert.Equal((true, true), ((bool)water["known"]!, (bool)water["weatherStale"]!));
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Weather from 7 hours ago", await alex.GetStringAsync("/potager/beds/" + box, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_box_with_no_size_says_what_it_needs()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        await api.ReadAsync("/v1/assistants");
        var box = await api.BedAsync(also: new { name = "Trough", reservoirLitres = 40 });
        await FillAsync(api, box, new { });
        Assert.Equal("Measure it, wide and long, and we can work out when it needs filling.", (string)(await WaterAsync(api))["says"]!);
        var bed = (await api.ReadAsync("/potager/v1/beds/" + box))["bed"]!;
        (bed["widthCm"], bed["lengthCm"]) = (100, 50);
        (await api.PutAsJsonAsync("/potager/v1/beds/" + box, bed, Ct)).EnsureSuccessStatusCode();
        // Measured, with no weather anywhere: an early estimate, and how to have a better one.
        var water = await WaterAsync(api);
        Assert.Equal((true, 0.5, true), ((bool)water["known"]!, (double)water["areaM2"]!, (bool)water["countedAsPlanted"]!));
        Assert.Contains("every day counts as hot and dry", (string)water["says"]!, StringComparison.Ordinal);
        using var alex = await foyer.SignInAsync("alex");
        var page = await alex.GetStringAsync("/potager/beds/" + box, Ct);
        Assert.Contains("href=\"/weather/place\"", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/potager/plantings/new?bed={box}\"", page, StringComparison.Ordinal);
        await api.PlantingAsync("Basil", box, 1, 30);
        Assert.False((bool)(await WaterAsync(api))["countedAsPlanted"]!);
    }
}
