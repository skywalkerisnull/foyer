using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Potager.Notifications;

namespace Potager.IntegrationTests;

/// <summary>What of the garden can be turned off: it's hidden and takes nothing new, nothing recorded goes, and no warning is hidden.</summary>
public sealed partial class SwitchTests(Services services)
{
    private const string Sprays = "/potager/v1/sprays", Products = "/potager/v1/spray-products", Garden_ = "/potager/v1/garden", Beds = "/potager/v1/beds";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]*)\"")] private static partial Regex Token();

    private static async Task TurnAsync(HttpClient api, string feature, bool on)
    {
        using var answer = await api.PutAsJsonAsync("/v1/settings/" + feature, new { value = on ? "true" : "false" }, Ct);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
        await Arrangement.SettleAsync();
    }

    /// <summary>Refused as turned off, in Foyer's words.</summary>
    private static async Task OffAsync(Task<HttpResponseMessage> asked, string title)
    {
        using var answer = await asked;
        var said = JsonNode.Parse(await answer.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal((HttpStatusCode.BadRequest, 9, $"{title} is turned off in Foyer's settings."), (answer.StatusCode, (int)said["code"]!, (string)said["message"]!));
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient browser, string path)
    {
        using var answer = await browser.GetAsync(path, Ct);
        return answer.StatusCode;
    }

    private static async Task<string> LaterAsync(HttpClient browser, string path, params (string Name, string Value)[] fields)
    {
        var token = Token().Match(await browser.GetStringAsync("/potager/garden", Ct)) is { Success: true } here ? here : Token().Match(await browser.GetStringAsync("/potager/jobs", Ct));
        using var ask = new HttpRequestMessage(HttpMethod.Post, path) { Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } }, Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token.Groups[1].Value), .. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))]) };
        using var answer = await browser.SendAsync(ask, Ct);
        Assert.True(answer.StatusCode == HttpStatusCode.Redirect, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync(Ct)}");
        return Uri.UnescapeDataString(answer.Headers.Location!.ToString());
    }

    private static string Wall => DateTime.UtcNow.AddHours(10).AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    private static async Task<JsonNode> BedAsync(HttpClient api, string id) => (await api.ReadAsync(Beds)).All("beds").Single(b => (string)b!["id"]! == id)!;
    private static async Task<JsonNode> PlantingAsync(HttpClient api, string id) => (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == id)!;
    private static async Task<string[]> JobsAsync(HttpClient api) => [.. (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Select(j => (string)j!["title"]!)];

    [Fact]
    public async Task With_spraying_off_nothing_new_is_recorded_and_every_warning_stays()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, other) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        var (tomatoes, basil) = (await api.PlantingAsync("Tomatoes", bed, 60, 0), await api.PlantingAsync("Basil", other, 60, 0));
        var product = (string)(await api.AddAsync(Products, new { name = "Copper", withholdingDays = 3, reapplyDays = 1 }))["id"]!;
        var unsaid = (string)(await api.AddAsync(Products, new { name = "Old tin" }))["id"]!;
        var spray = (string)(await api.AddAsync(Sprays, new { spray = new { productId = product, bedIds = new[] { bed } } }))["id"]!;
        await api.AddAsync(Sprays, new { spray = new { productId = unsaid, bedIds = new[] { other } }, labelDoesntSay = true });
        await TurnAsync(api, Switches.Spraying, false);

        await OffAsync(api.GetAsync("/potager/v1/spray-outlook", Ct), "Spraying");
        await OffAsync(api.PostAsJsonAsync(Products, new { name = "Soap" }, Ct), "Spraying");
        await OffAsync(api.PostAsJsonAsync(Sprays, new { spray = new { productId = product, bedIds = new[] { other } } }, Ct), "Spraying");
        await OffAsync(api.PostAsJsonAsync("/potager/v1/spray-waits", new { }, Ct), "Spraying");
        Assert.DoesNotContain(await JobsAsync(api), j => j.StartsWith("Spray again", StringComparison.Ordinal) || j.StartsWith("Pick ", StringComparison.Ordinal));

        // Everywhere it says not to pick, it still does.
        Assert.StartsWith("No picking until ", (string)(await PlantingAsync(api, tomatoes))["noPicking"]!, StringComparison.Ordinal);
        Assert.Contains("check the label", (string)(await PlantingAsync(api, basil))["noPicking"]!, StringComparison.Ordinal);
        using var alex = await foyer.SignInAsync("alex");
        foreach (var page in new[] { "/potager/plantings/" + tomatoes, "/potager/beds/" + bed, "/potager/garden", "/potager/harvests/new", "/potager/spray" }) Assert.Contains("No picking until", await alex.GetStringAsync(page, Ct), StringComparison.Ordinal);
        foreach (var page in new[] { "/potager/plantings/" + basil, "/potager/harvests/new", "/potager/spray" }) Assert.Contains("heck the label", await alex.GetStringAsync(page, Ct), StringComparison.Ordinal);

        // The menu and the bed offer nothing new, and the warning leads to what was sprayed.
        var garden = await alex.GetStringAsync("/potager/garden", Ct);
        Assert.DoesNotContain("href=\"/potager/spray\"", garden, StringComparison.Ordinal);
        var its = await alex.GetStringAsync("/potager/beds/" + bed, Ct);
        Assert.DoesNotContain("I've sprayed here", WebUtility.HtmlDecode(its), StringComparison.Ordinal);
        Assert.Contains("href=\"/potager/spray\"", its, StringComparison.Ordinal);
        foreach (var page in new[] { "/potager/spray/new", "/potager/spray/products/new" }) Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex, page));
        var diary = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/spray", Ct));
        Assert.Contains("Spraying is turned off", diary, StringComparison.Ordinal);
        foreach (var gone in new[] { "I've sprayed", "Tell me when", "How this is worked out", "Add one" }) Assert.DoesNotContain(gone, diary, StringComparison.Ordinal);

        Assert.Contains("href=\"/potager/spray\">What was sprayed", await alex.GetStringAsync("/potager/harvests/new", Ct), StringComparison.Ordinal);

        // Putting its days right, and taking a mistake out, go on.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(alex, "/potager/spray/products/" + unsaid));
        var old = (await api.ReadAsync(Products)).All("products").Single(p => (string)p!["id"]! == unsaid)!;
        old["withholdingDays"] = 7;
        (await api.PutAsJsonAsync($"{Products}/{unsaid}", old, Ct)).EnsureSuccessStatusCode();
        Assert.Contains($"/potager/spray/{spray}/remove", diary, StringComparison.Ordinal);
        (await api.DeleteAsync($"{Sprays}/{spray}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal("", (string?)(await PlantingAsync(api, tomatoes))["noPicking"] ?? "");
    }

    [Fact]
    public async Task A_spray_that_waited_on_a_phone_is_recorded_with_spraying_off()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, gone) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        var tomatoes = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = (string)(await api.AddAsync(Products, new { name = "Copper", withholdingDays = 3 }))["id"]!;
        (await api.DeleteAsync($"{Beds}/{gone}", Ct)).EnsureSuccessStatusCode();
        using var alex = await foyer.SignInAsync("alex");
        var open = await alex.GetStringAsync("/potager/spray/new", Ct);
        await TurnAsync(api, Switches.Spraying, false);
        // The form was open when it went off: someone did spray.
        var its = Guid.NewGuid().ToString();
        using (var sent = await alex.PostAsync("/potager/spray/new", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(open).Groups[1].Value), new("_handler", "spray"), new("Form.Id", its), new("Form.Product", product), new("Form.At", Wall), new("beds", bed)]), Ct))
            Assert.EndsWith("/potager/spray?recorded=" + its, sent.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.StartsWith("No picking until ", (string)(await PlantingAsync(api, tomatoes))["noPicking"]!, StringComparison.Ordinal);
        (await api.DeleteAsync($"{Sprays}/{its}", Ct)).EnsureSuccessStatusCode();

        // What's wrong with one is still said, and it stays on the phone.
        var refused = await LaterAsync(alex, "/potager/spray/new", ("_handler", "spray"), ("Form.Id", Guid.NewGuid().ToString()), ("Form.Product", product), ("Form.At", Wall), ("beds", gone));
        Assert.Contains("/potager/spray/new?error=What was sprayed has been removed.", refused, StringComparison.Ordinal);
        Assert.EndsWith("&keep=1", refused, StringComparison.Ordinal);
        // Put right from its own form, which is an ordinary one, it's taken.
        var id = Guid.NewGuid().ToString();
        var page = await alex.GetStringAsync("/potager/spray/new?again=" + Guid.NewGuid(), Ct);
        using (var right = await alex.PostAsync("/potager/spray/new", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(page).Groups[1].Value), new("_handler", "spray"), new("Form.Id", id), new("Form.Product", product), new("Form.At", Wall), new("beds", bed)]), Ct))
            Assert.Equal("/potager/spray?recorded=" + id, right.Headers.Location!.OriginalString.Replace(foyer.Address.ToString().TrimEnd('/'), "", StringComparison.Ordinal));
        Assert.StartsWith("No picking until ", (string)(await PlantingAsync(api, tomatoes))["noPicking"]!, StringComparison.Ordinal);
        (await api.DeleteAsync($"{Sprays}/{id}", Ct)).EnsureSuccessStatusCode();

        // And one from the queue with nothing wrong.
        Assert.DoesNotContain("error=", await LaterAsync(alex, "/potager/spray/new", ("_handler", "spray"), ("Form.Id", Guid.NewGuid().ToString()), ("Form.Product", product), ("Form.At", Wall), ("beds", bed)), StringComparison.Ordinal);
        Assert.StartsWith("No picking until ", (string)(await PlantingAsync(api, tomatoes))["noPicking"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_wicking_off_the_boxes_nothing_reminds_of_are_named_first()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        async Task<string> SaysAsync(string value) => (string?)(await api.ReadAsync($"/v1/features/{Switches.Wicking}/effect?on={value}"))["says"] ?? "";
        const string InJobs = "Watering is only in Jobs: no notification.";
        var two = await api.BedAsync(also: new { name = "Box 2", kind = "BED_KIND_RAISED", reservoirLitres = 100, waterEveryDays = 3 });
        await api.BedAsync();
        // Its days are never up while nothing's in it, so it's named for that.
        Assert.Equal("Nothing is recorded as growing in Box 2, so nothing will remind you to water it. " + InJobs, await SaysAsync("false"));
        await api.PlantingAsync("Tomatoes", two, 5, 60);
        Assert.Equal(InJobs, await SaysAsync("false"));
        foreach (var name in new[] { "Box 1", "Box 3" }) await api.BedAsync(also: new { name, kind = "BED_KIND_RAISED", reservoirLitres = 100 });
        Assert.StartsWith("Nothing will remind you to water Box 1 and Box 3: they have no days set. ", await SaysAsync("false"), StringComparison.Ordinal);
        await TurnAsync(api, Switches.Wicking, false);
        Assert.Equal("", await SaysAsync("true"));
    }

    [Fact]
    public async Task With_wicking_off_a_box_is_watered_by_its_days_and_what_it_holds_is_kept()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var box = await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120, reservoirLitres = 100, hasFloat = true, waterEveryDays = 1 });
        await api.PlantingAsync("Tomatoes", box, 30, 60);
        await api.AddAsync($"{Beds}/{box}:fill", new { filledAt = DateTime.UtcNow.AddDays(-2).ToString("O") });
        var today = await api.BedAsync(also: new { name = "Box 2", kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120, reservoirLitres = 100, waterEveryDays = 1 });
        await api.PlantingAsync("Tomatoes", today, 30, 60);
        await api.AddAsync($"{Beds}/{today}:fill", new { });
        Assert.DoesNotContain("Water Box 1", await JobsAsync(api));
        await TurnAsync(api, Switches.Wicking, false);

        // Filled today, it has had its water.
        Assert.Equal(["Water Box 1"], (await JobsAsync(api)).Where(j => j.StartsWith("Water", StringComparison.Ordinal)));
        Assert.Empty((await api.ReadAsync("/potager/v1/jobs")).All("doneToday"));
        await OffAsync(api.GetAsync("/potager/v1/boxes", Ct), "Wicking boxes");
        await OffAsync(api.PostAsJsonAsync($"{Beds}/{box}:fill", new { }, Ct), "Wicking boxes");
        using var alex = await foyer.SignInAsync("alex");
        foreach (var page in new[] { "/potager/garden", "/potager/beds/" + box }) Assert.DoesNotContain("wicking", await alex.GetStringAsync(page, Ct), StringComparison.OrdinalIgnoreCase);
        var edit = await alex.GetStringAsync($"/potager/beds/{box}/edit", Ct);
        Assert.DoesNotContain("wicking", edit, StringComparison.OrdinalIgnoreCase);
        var revision = Regex.Match(edit, "name=\"Form.Revision\" value=\"([^\"]*)\"").Groups[1].Value;
        using (var saved = await alex.PostAsync($"/potager/beds/{box}/edit", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(edit).Groups[1].Value), new("_handler", "bed"), new("Form.Name", "By the tank"), new("Form.Kind", "Raised"), new("Form.Wide", "2.4"), new("Form.Long", "1.2"), new("Form.Water", "2"), new("Form.Revision", WebUtility.HtmlDecode(revision))]), Ct))
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        // Nothing new is taken, and a copy is a raised bed.
        Assert.Equal(["reservoir_litres", "has_float"], await (await api.PostAsJsonAsync(Beds, new { name = "Box 9", kind = "BED_KIND_RAISED", reservoirLitres = 80, hasFloat = true }, Ct)).RefusedAsync());
        var copy = Assert.Single((await api.AddAsync($"{Beds}/{today}:copy", new { })).All("beds"))!;
        Assert.Equal((0, false), ((int)copy["reservoirLitres"]!, (bool)copy["hasFloat"]!));
        // Its page is saved as a tree by mistake, and put back: what it holds is still kept.
        foreach (var kind in new[] { "BED_KIND_TREE", "BED_KIND_RAISED" })
        {
            var said = await BedAsync(api, box);
            (said["kind"], said["reservoirLitres"], said["hasFloat"]) = (kind, 0, false);
            (await api.PutAsJsonAsync($"{Beds}/{box}", said, Ct)).EnsureSuccessStatusCode();
        }

        await TurnAsync(api, Switches.Wicking, true);
        var after = await BedAsync(api, box);
        Assert.Equal(("By the tank", 100, true, 2), ((string)after["name"]!, (int)after["reservoirLitres"]!, (bool)after["hasFloat"]!, (int)after["waterEveryDays"]!));
        Assert.Single((await api.ReadAsync($"{Beds}/{box}/fills")).All("fills"));
        Assert.All((await api.ReadAsync("/potager/v1/boxes")).All("boxes"), b => Assert.True((bool)b!["known"]!));
    }

    [Fact]
    public async Task What_a_box_used_while_wicking_was_off_teaches_nothing()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var box = await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120, reservoirLitres = 100, waterEveryDays = 3 });
        await foyer.DryAsync(api);
        await api.PlantingAsync("Tomatoes", box, 100, 0);
        async Task<(string Id, double Before, double After)> FillAsync(string? found = null, int daysAgo = 0)
        {
            var fill = (await api.AddAsync($"{Beds}/{box}:fill", new { found = found ?? "FOUND_UNSPECIFIED", filledAt = daysAgo == 0 ? "" : DateTime.UtcNow.AddDays(-daysAgo).ToString("O") }))["fill"]!;
            return ((string)fill["id"]!, (double)fill["factorBefore"]!, (double)fill["factorAfter"]!);
        }

        await FillAsync(daysAgo: 21);
        await TurnAsync(api, Switches.Wicking, false);
        using (foyer.InItsHome())
        await using (var scope = foyer.Of("potager").Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<FillNotices>().RunOnceAsync(Ct);
        await TurnAsync(api, Switches.Wicking, true);

        // One from meanwhile was held on a phone until now, and the gap goes on after it. Taken back, it's after the one before.
        foreach (var takenBack in new[] { false, true })
        {
            var held = await FillAsync(daysAgo: 17);
            if (takenBack) (await api.DeleteAsync("/potager/v1/fills/" + held.Id, Ct)).EnsureSuccessStatusCode();
            // It was watered by hand meanwhile, so half left says nothing of how much it uses.
            var after = await FillAsync("FOUND_ABOUT_HALF");
            Assert.Equal((1.2, 1.2), (after.Before, after.After));
            (await api.DeleteAsync("/potager/v1/fills/" + after.Id, Ct)).EnsureSuccessStatusCode();
            if (!takenBack) (await api.DeleteAsync("/potager/v1/fills/" + held.Id, Ct)).EnsureSuccessStatusCode();
        }

        // From one that's recorded as it's filled, it learns as before.
        await FillAsync();
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var command = data.CreateCommand("UPDATE potager.fills SET filled_at = filled_at - interval '4 days'")) await command.ExecuteNonQueryAsync(Ct);
        var learned = await FillAsync("FOUND_EMPTY");
        Assert.True(learned.Before < learned.After, $"{learned.Before} {learned.After}");
    }

    [Fact]
    public async Task With_wicking_off_the_page_for_drawing_offers_a_raised_bed()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        await api.AreaAsync("Back");
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Wicking box", await alex.GetStringAsync("/potager/garden/edit", Ct), StringComparison.Ordinal);
        await TurnAsync(api, Switches.Wicking, false);
        foreach (var path in new[] { "/potager/garden/edit", "/potager/garden/edit?add=box" })
        {
            var page = await alex.GetStringAsync(path, Ct);
            Assert.Contains("aised bed", page, StringComparison.Ordinal);
            foreach (var gone in new[] { "wicking", "litres" }) Assert.DoesNotContain(gone, page, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task A_fill_pressed_on_a_page_from_before_it_went_off_is_answered()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120, reservoirLitres = 100 });
        using var alex = await foyer.SignInAsync("alex");
        var page = await alex.GetStringAsync("/potager/jobs", Ct);
        var job = (string)(await api.ReadAsync("/potager/v1/jobs")).All("jobs").Single(j => (string)j!["kind"]! == "JOB_KIND_FIRST_FILL")!["id"]!;
        await TurnAsync(api, Switches.Wicking, false);
        using var answer = await alex.PostAsync("/potager/jobs/done", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(page).Groups[1].Value), new("id", job)]), Ct);
        Assert.Equal("/potager/jobs?kept=off", answer.Headers.Location!.ToString());
        Assert.Contains("wasn't saved. Wicking boxes is turned off", WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/jobs?kept=off", Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_assistant_is_told_whats_off_rather_than_that_its_done()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var box = await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", reservoirLitres = 100, hasFloat = true });
        foreach (var feature in new[] { Switches.Wicking, Switches.Map }) await TurnAsync(api, feature, false);
        await api.ReadAsync("/v1/assistants");
        await using var helper = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(foyer.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await foyer.AssistantAsync("parent"), ownsHttpClient: true), cancellationToken: Ct);
        await helper.CallToolAsync("ask_for_access", new Dictionary<string, object?> { ["part"] = "potager", ["change"] = true }, cancellationToken: Ct);
        await api.AddAsync($"/v1/assistant-asks/{(string)(await api.ReadAsync("/v1/assistant-asks")).All("asks").Last()!["id"]!}:answer", new { yes = true, hours = 1 });
        foreach (var (tool, with, says) in new (string, Dictionary<string, object?>, string)[]
        {
            ("get_garden_map", [], Switches.Says(Switches.Map)), ("update_bed", new() { ["bedId"] = box, ["hasFloat"] = false }, Switches.Says(Switches.Wicking)), ("update_bed", new() { ["bedId"] = box, ["reservoirLitres"] = 0 }, Switches.Says(Switches.Wicking)),
        })
        {
            var result = await helper.CallToolAsync(tool, with, cancellationToken: Ct);
            Assert.True(result.IsError);
            Assert.Contains(says, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)), StringComparison.Ordinal);
        }

        await helper.CallToolAsync("update_bed", new Dictionary<string, object?> { ["bedId"] = box, ["name"] = "By the tank" }, cancellationToken: Ct);
        var after = await BedAsync(api, box);
        Assert.Equal(("By the tank", 100, true), ((string)after["name"]!, (int)after["reservoirLitres"]!, (bool)after["hasFloat"]!));
    }

    [Fact]
    public async Task A_fill_ticked_before_it_went_off_stays_on_the_phone_saying_why()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var box = await api.BedAsync(also: new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 240, lengthCm = 120, reservoirLitres = 100 });
        var job = (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Single(j => (string)j!["kind"]! == "JOB_KIND_FIRST_FILL")!;
        await TurnAsync(api, Switches.Wicking, false);
        using var alex = await foyer.SignInAsync("alex");
        foreach (var said in new[] { await LaterAsync(alex, "/potager/jobs/done", ("id", (string)job["id"]!)), await LaterAsync(alex, $"/potager/beds/{box}/fill", ("id", Guid.NewGuid().ToString())) })
        {
            Assert.Contains("error=Wicking boxes is turned off in Foyer's settings.", said.Replace('+', ' '), StringComparison.Ordinal);
            Assert.Contains("keep=1", said, StringComparison.Ordinal);
        }

        await TurnAsync(api, Switches.Wicking, true);
        Assert.Empty((await api.ReadAsync($"{Beds}/{box}/fills")).All("fills"));
    }

    [Fact]
    public async Task With_the_map_off_the_list_is_the_garden_and_whats_drawn_is_kept()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        // Known by name, as whoever moves something has to be to undo it.
        await api.ReadAsync("/v1/assistants");
        var (back, side) = (await api.AreaAsync("Back"), await api.AreaAsync("Side"));
        foreach (var (name, area) in new[] { ("Peas bed", back), ("Shady bed", side) })
            await api.AddAsync(Beds, new { name, kind = "BED_KIND_BED", widthCm = 100, lengthCm = 100, placement = new { areaId = area, xCm = 200, yCm = 200 } });
        var peas = (string)(await api.ReadAsync(Beds)).All("beds").Single(b => (string)b!["name"]! == "Peas bed")!["id"]!;
        var drawn = (await api.ReadAsync(Garden_))["beds"]!.ToJsonString();
        var undo = (string?)(await api.ReadAsync(Garden_))["lastMove"]?["id"];
        Assert.NotNull(undo);
        using var alex = await foyer.SignInAsync("alex");
        Assert.DoesNotContain("Shady bed", await alex.GetStringAsync("/potager/garden/" + back, Ct), StringComparison.Ordinal);
        await TurnAsync(api, Switches.Map, false);

        // Every area's, each saying which.
        foreach (var path in new[] { "/potager/garden", "/potager/garden/" + back })
        {
            var page = await alex.GetStringAsync(path, Ct);
            foreach (var has in new[] { "Peas bed", "Shady bed", "Back · ", "Side · " }) Assert.Contains(has, WebUtility.HtmlDecode(page), StringComparison.Ordinal);
            foreach (var gone in new[] { "id=\"map-", "/garden/edit", "/garden/setup", "See it from above" }) Assert.DoesNotContain(gone, page, StringComparison.Ordinal);
        }

        foreach (var path in new[] { "/potager/garden/edit", "/potager/garden/setup" }) Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex, path));
        await OffAsync(api.PostAsJsonAsync("/potager/v1/areas", new { name = "Patio", widthCm = 300, lengthCm = 300 }, Ct), "Garden map");
        Assert.Equal(["placement"], await (await api.PostAsJsonAsync(Beds, new { name = "Another", widthCm = 100, lengthCm = 100, placement = new { areaId = back, xCm = 400, yCm = 400 } }, Ct)).RefusedAsync());
        Assert.DoesNotContain(back, await alex.GetStringAsync("/potager/offline/data", Ct), StringComparison.Ordinal);
        // A copy goes nowhere on the map, so there's no room to run out of and nothing to undo.
        var copies = (await api.AddAsync($"{Beds}/{peas}:copy", new { count = 20 })).All("beds");
        Assert.Equal(20, copies.Count(b => b!["placement"] is null));
        foreach (var copy in copies) (await api.DeleteAsync($"{Beds}/{(string)copy!["id"]!}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(undo, (string?)(await api.ReadAsync(Garden_))["lastMove"]?["id"]);
        await TurnAsync(api, Switches.Map, true);
        Assert.Equal(drawn, (await api.ReadAsync(Garden_))["beds"]!.ToJsonString());
        Assert.Contains("id=\"map-", await alex.GetStringAsync("/potager/garden/" + back, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_seed_bank_off_planting_goes_by_their_own_list_and_the_packets_are_kept()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var plant = await api.PlantAsync("Basil");
        var packet = (string)(await api.AddAsync("/potager/v1/seed-packets:add", new { packets = new[] { new { plantId = plant, variety = "Sweet Genovese" } } })).All("packets").Single()!["id"]!;
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Sweet Genovese", await alex.GetStringAsync("/potager/plantings/new", Ct), StringComparison.Ordinal);
        await TurnAsync(api, Switches.Seeds, false);

        await OffAsync(api.GetAsync("/potager/v1/seed-packets", Ct), "Seed bank");
        Assert.DoesNotContain("Sweet Genovese", (await api.ReadAsync("/potager/v1/planting-guide")).ToJsonString(), StringComparison.Ordinal);
        foreach (var path in new[] { "/potager/plants", "/potager/plantings/new", "/potager/harvests/new", "/potager/plantings/" + planting })
        {
            var page = await alex.GetStringAsync(path, Ct);
            foreach (var gone in new[] { "Sweet Genovese", "href=\"/potager/seeds", "Kept seed from it" }) Assert.DoesNotContain(gone, page, StringComparison.Ordinal);
        }

        foreach (var path in new[] { "/potager/seeds", "/potager/seeds/new" }) Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex, path));
        Assert.DoesNotContain("/potager/seeds/", await alex.GetStringAsync("/potager/offline/data", Ct), StringComparison.Ordinal);
        // A packet that was sown from, on a phone that hadn't heard, is recorded; a new one isn't chosen.
        var sown = new { plantId = plant, packetId = packet, bedId = bed, startedOn = Garden.Day(-1) };
        Assert.Equal(["packet_id"], await (await api.PostAsJsonAsync("/potager/v1/plantings", sown, Ct)).RefusedAsync());
        var went = (string)(await api.AddAsync("/potager/v1/plantings?waited=true", sown))["id"]!;
        Assert.Equal(packet, (string)(await PlantingAsync(api, went))["packetId"]!);
        (await api.DeleteAsync("/potager/v1/plantings/" + went, Ct)).EnsureSuccessStatusCode();
        // What only hidden seed keeps says so.
        using (var kept = await api.DeleteAsync("/potager/v1/plants/" + plant, Ct)) Assert.Contains("The seed bank is turned off", await kept.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("The seed bank is turned off", await alex.GetStringAsync($"/potager/plants/{plant}?kept=1", Ct), StringComparison.Ordinal);
        // With a connection it's refused. Seed that was kept on a phone that hadn't heard is saved with its harvest, and with a finish.
        Assert.Equal(["save_seed"], await (await api.PostAsJsonAsync("/potager/v1/harvests", new { harvest = new { plantingId = planting, amount = 500, unit = "HARVEST_UNIT_GRAM" }, saveSeed = true }, Ct)).RefusedAsync());
        Assert.Empty((await api.ReadAsync("/potager/v1/harvests")).All("harvests"));
        var picked = await LaterAsync(alex, "/potager/harvests/new", ("_handler", "harvest"), ("Form.Id", Guid.NewGuid().ToString()), ("Form.What", "planting:" + planting), ("Form.On", Garden.Day(0)), ("Form.Amount", "500"), ("Form.Unit", "Gram"), ("Form.Seed", "true"));
        Assert.DoesNotContain("error=", picked, StringComparison.Ordinal);
        Assert.Contains(Switches.SeedKept, await alex.GetStringAsync(picked, Ct), StringComparison.Ordinal);
        Assert.Single((await api.ReadAsync("/potager/v1/harvests")).All("harvests"));
        var basil = await api.PlantingAsync("Basil", bed, 60, 0);
        var finished = await LaterAsync(alex, $"/potager/plantings/{basil}?finish=1", ("_handler", "finish"), ("Finish.Outcome", "Well"), ("Finish.On", Garden.Day(0)), ("Finish.Seed", "true"));
        Assert.Contains(Switches.SeedKept, await alex.GetStringAsync(finished, Ct), StringComparison.Ordinal);
        await TurnAsync(api, Switches.Seeds, true);
        Assert.Equal(3, (await api.ReadAsync("/potager/v1/seed-packets")).All("packets").Count);
    }
}
