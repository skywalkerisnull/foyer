using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Potager.Notifications;

namespace Potager.IntegrationTests;

/// <summary>What was sprayed, and what may not be picked because of it.</summary>
public sealed partial class SprayDiaryTests(Services services)
{
    private const string Sprays = "/potager/v1/sprays", Products = "/potager/v1/spray-products", Harvests = "/potager/v1/harvests", Waits = "/potager/v1/spray-waits";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")] private static partial Regex Token();

    private static string Moment(double daysAgo) => DateTimeOffset.UtcNow.AddDays(-daysAgo).ToString("O", CultureInfo.InvariantCulture);
    private static async Task<string> ProductAsync(HttpClient api, string name = "Copper", int? days = 3, int again = 0) => (string)(await api.AddAsync(Products, new { name, withholdingDays = days, reapplyDays = again }))["id"]!;
    private static Task<JsonNode> SprayAsync(HttpClient api, string product, string[] beds, double daysAgo = 0, string[]? plantings = null, bool unsaid = false) =>
        api.AddAsync(Sprays, new { spray = new { productId = product, bedIds = beds, plantingIds = plantings ?? [], sprayedAt = daysAgo == 0 ? "" : Moment(daysAgo) }, labelDoesntSay = unsaid });
    private static async Task<string> SaysAsync(HttpClient api, string planting) => (string?)(await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == planting)!["noPicking"] ?? "";
    private static async Task<JsonNode> PickAsync(HttpClient api, string planting, bool pantry = false, int on = 0) =>
        await api.AddAsync(Harvests, new { harvest = new { plantingId = planting, amount = 500, unit = "HARVEST_UNIT_GRAM", pickedOn = Garden.Day(on) }, putInPantry = pantry });
    private static async Task<int> JobsAsync(HttpClient api, string title) => (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Count(j => ((string)j!["title"]!).StartsWith(title, StringComparison.Ordinal));

    [Fact]
    public async Task A_spray_is_recorded_as_whoever_did_it_at_the_time_they_say()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        // Opening Foyer is what makes someone known.
        await api.ReadAsync("/v1/assistants");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 10);
        var at = Moment(1);
        var saved = await api.AddAsync(Sprays, new { spray = new { productId = await ProductAsync(api), bedIds = new[] { bed }, sprayedAt = at } });
        Assert.Equal(("Test", "Copper", "Back fence", 3), (((string)saved["sprayedBy"]!).Split(' ')[0], (string)saved["productName"]!, (string)saved["where"]!, (int)saved["withholdingDays"]!));
        Assert.Equal(DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUnixTimeSeconds(), DateTimeOffset.Parse((string)saved["sprayedAt"]!, CultureInfo.InvariantCulture).ToUnixTimeSeconds());
        // The day of spraying isn't one of the three.
        var until = Assert.Single((await api.ReadAsync(Sprays)).All("noPicking"))!;
        Assert.Equal((planting, Garden.Day(3)), ((string)until["plantingId"]!, (string)until["until"]!));
        Assert.StartsWith("No picking until ", await SaysAsync(api, planting), StringComparison.Ordinal);
        Assert.Contains((await api.ReadAsync("/potager/v1/garden")).All("beds").Single()!.All("marks"), m => (string)m! == "MARK_NO_PICKING");

        // A label's figure put right is for the next one, until somebody says it was wrong before too.
        await DaysAsync(api, 20);
        Assert.Equal(3, (int)(await api.ReadAsync(Sprays)).All("sprays").Single()!["withholdingDays"]!);
    }

    [Fact]
    public async Task The_same_spray_sent_twice_is_one()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, product, id) = (await api.BedAsync(), await ProductAsync(api), Guid.NewGuid());
        object spray = new { spray = new { id, productId = product, bedIds = new[] { bed } } };
        await Task.WhenAll(api.AddAsync(Sprays, spray), api.AddAsync(Sprays, spray));
        Assert.Single((await api.ReadAsync(Sprays)).All("sprays"));
        Assert.Equal(["id"], await (await api.PostAsJsonAsync(Sprays, new { spray = new { id, productId = product, bedIds = new[] { bed }, note = "Another" } }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task A_product_with_no_days_has_to_be_answered_for()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = await ProductAsync(api, days: null);
        object Spray(int? days = null) => new { productId = product, bedIds = new[] { bed }, withholdingDays = days };
        Assert.Equal(["withholding_days"], await (await api.PostAsJsonAsync(Sprays, new { spray = Spray() }, Ct)).RefusedAsync());
        Assert.Equal(["withholding_days"], await (await api.PostAsJsonAsync(Sprays, new { spray = Spray(2), labelDoesntSay = true }, Ct)).RefusedAsync());

        // It says to check, on the plant, on the job to pick it and at each harvest, for as long as nobody knows.
        await SprayAsync(api, product, [bed], 40, unsaid: true);
        Assert.Contains("check the label before picking", await SaysAsync(api, planting), StringComparison.Ordinal);
        Assert.Contains((await api.ReadAsync("/potager/v1/jobs")).All("jobs"), j => ((string)j!["detail"]!).Contains("check the label", StringComparison.Ordinal));
        for (var i = 0; i < 2; i++) Assert.Contains("check the label", (string)(await PickAsync(api, planting))["harvest"]!["sprayWarning"]!, StringComparison.Ordinal);

        // Said with another spray, they're the product's, and the first one's too: forty days ago is long over.
        Assert.Equal(2, (int)(await api.AddAsync(Sprays, new { spray = Spray(2) }))["withholdingDays"]!);
        Assert.All((await api.ReadAsync(Sprays)).All("sprays"), s => Assert.Equal(2, (int)s!["withholdingDays"]!));
        Assert.Equal(2, (int)(await api.ReadAsync(Products)).All("products").Single()!["withholdingDays"]!);
        Assert.Equal(["withholding_days"], await (await api.PostAsJsonAsync(Sprays, new { spray = Spray(1) }, Ct)).RefusedAsync());
    }

    [Theory, InlineData(3), InlineData(null)]
    public async Task Picking_inside_the_days_is_kept_marked_and_stays_out_of_the_pantry(int? days)
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, -2);
        Assert.Equal("PANTRY_READY", (string)(await PickAsync(api, planting, pantry: true))["pantry"]!);
        async Task<bool> ListedAsync() => (await api.ReadAsync("/mise/v1/pantry-items")).All("items").Any(i => ((string)i!["name"]!).StartsWith("Tomato", StringComparison.OrdinalIgnoreCase) && (bool?)i["inSeason"] == true);
        Assert.True(await ListedAsync());
        var spray = await SprayAsync(api, await ProductAsync(api, days: days), [bed], unsaid: days is null);
        Assert.Equal((false, ""), (await ListedAsync(), (string?)spray["pantryNote"] ?? ""));
        // The one picked before the spray can't put it back there while the days run.
        var first = (await api.ReadAsync(Harvests)).All("harvests").Single()!;
        Assert.Equal((false, false), ((bool?)first["inPantry"] ?? false, (bool?)first["forPantry"] ?? false));
        await api.AddAsync($"{Harvests}/{(string)first["id"]!}:putInPantry", new { });
        Assert.False(await ListedAsync());

        var early = await PickAsync(api, planting, pantry: true);
        Assert.Equal("PANTRY_UNSPECIFIED", (string?)early["pantry"] ?? "PANTRY_UNSPECIFIED");
        Assert.NotEmpty((string)early["harvest"]!["sprayWarning"]!);
        var put = await api.AddAsync($"{Harvests}/{(string)early["harvest"]!["id"]!}:putInPantry", new { });
        Assert.False((bool?)put["harvest"]!["inPantry"] ?? false);
        // The one picked before it was sprayed that day isn't too early.
        Assert.Equal([false, true], (await api.ReadAsync(Harvests)).All("harvests").Select(h => ((string?)h!["sprayWarning"] ?? "").Length > 0).Order());

        // Recorded by mistake, it takes what it said with it.
        (await api.DeleteAsync($"{Sprays}/{(string)spray["id"]!}", Ct)).EnsureSuccessStatusCode();
        Assert.All((await api.ReadAsync(Harvests)).All("harvests"), h => Assert.Equal("", (string?)h!["sprayWarning"] ?? ""));
        Assert.Equal("", await SaysAsync(api, planting));
    }

    [Fact]
    public async Task A_spray_covers_what_was_in_then_and_follows_it()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, other) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        var tomatoes = await api.PlantingAsync("Tomatoes", bed, 60, 10);
        var basil = await api.PlantingAsync("Basil", other, 60, 10);
        await SprayAsync(api, await ProductAsync(api, days: 20), [bed], 5);

        // In since, it isn't covered. In before, and only recorded now, it is.
        Assert.Equal("", await SaysAsync(api, await api.PlantingAsync("Lettuce", bed, 2, 40)));
        Assert.NotEqual("", await SaysAsync(api, await api.PlantingAsync("Carrots", bed, 30, 40)));

        // Moved, it takes its warning with it, and what's moved in has none.
        async Task MoveAsync(string planting, string to)
        {
            var its = (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == planting)!;
            (its["bedId"], its["movedOn"]) = (to, Garden.Day(0));
            (await api.PutAsJsonAsync("/potager/v1/plantings/" + planting, its, Ct)).EnsureSuccessStatusCode();
        }

        await MoveAsync(tomatoes, other);
        await MoveAsync(basil, bed);
        Assert.NotEqual("", await SaysAsync(api, tomatoes));
        Assert.Equal("", await SaysAsync(api, basil));

        // Only some of a bed.
        var soap = await ProductAsync(api, "Soap", 1);
        await SprayAsync(api, soap, [], plantings: [basil]);
        Assert.NotEqual("", await SaysAsync(api, basil));
        // One that wasn't in yet can't have been sprayed.
        Assert.Equal(["planting_ids"], await (await api.PostAsJsonAsync(Sprays, new { spray = new { productId = soap, plantingIds = new[] { basil }, sprayedAt = Moment(90) } }, Ct)).RefusedAsync());
        Assert.Equal(["product_id", "bed_ids"], await (await api.PostAsJsonAsync(Sprays, new { spray = new { } }, Ct)).RefusedAsync());
        Assert.Equal(["sprayed_at"], await (await api.PostAsJsonAsync(Sprays, new { spray = new { productId = soap, bedIds = new[] { bed }, sprayedAt = Moment(-1) } }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task A_harvest_that_only_names_the_plant_and_a_tree_nobody_planted_are_warned_of_too()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var tree = await api.BedAsync(also: new { name = "Lemon", kind = "BED_KIND_TREE" });
        await SprayAsync(api, await ProductAsync(api), [bed, tree]);
        var picked = await api.AddAsync(Harvests, new { harvest = new { plantId = await api.PlantAsync("Tomatoes"), amount = 1, unit = "HARVEST_UNIT_KILOGRAM" } });
        Assert.StartsWith("Picked too early", (string)picked["harvest"]!["sprayWarning"]!, StringComparison.Ordinal);
        Assert.Equal(["Lemon", "Tomatoes, Back fence"], (await api.ReadAsync(Sprays)).All("noPicking").Select(h => (string)h!["name"]!).Order());
        Assert.StartsWith("No picking until", (string)(await api.ReadAsync("/potager/v1/beds/" + tree))["bed"]!["noPicking"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_sprayed_is_put_away_and_not_lost()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = await ProductAsync(api);
        await SprayAsync(api, product, [bed]);
        (await api.DeleteAsync($"{Products}/{product}", Ct)).EnsureSuccessStatusCode();
        Assert.True((bool)(await api.ReadAsync(Products)).All("products").Single()!["putAway"]!);
        Assert.StartsWith("No picking until", await SaysAsync(api, planting), StringComparison.Ordinal);
        Assert.Equal(["product_id"], await (await api.PostAsJsonAsync(Sprays, new { spray = new { productId = product, bedIds = new[] { bed } } }, Ct)).RefusedAsync());
        // Its name is free.
        await ProductAsync(api);
    }

    [Fact, Setting("potager.spray_again")]
    public async Task Spray_again_comes_up_two_days_ahead_and_goes_with_a_new_spray()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var bed = await api.BedAsync("Lemon");
        await api.PlantingAsync("Tomatoes", bed, 60, 90);
        var product = await ProductAsync(api, days: 0, again: 10);
        const string Again = "Spray again: Copper on Lemon";
        // Its label allows it in three days.
        await SprayAsync(api, product, [bed], 8);
        Assert.Equal(0, await JobsAsync(api, Again));
        (await api.PutAsJsonAsync("/v1/settings/potager.spray_again", new { value = "3" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && await JobsAsync(api, Again) == 0; i++) await Task.Delay(100, Ct);
        var job = (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Single(j => (string)j!["title"]! == Again)!;
        Assert.False((bool?)job["pressing"] ?? false);

        // Not this time, which isn't a child's to say.
        var done = $"/potager/v1/jobs/{(string)job["id"]!}:done";
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(done, new { }, Ct)).StatusCode);
        await SprayAsync(api, product, [bed]);
        Assert.Equal(0, await JobsAsync(api, Again));
    }

    [Fact]
    public async Task A_child_sees_the_diary_and_cant_add_to_it()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var bed = await api.BedAsync();
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = await ProductAsync(api);
        var spray = (string)(await SprayAsync(api, product, [bed]))["id"]!;
        Assert.False((bool?)(await child.ReadAsync(Sprays)).All("sprays").Single()!["mayDelete"] ?? false);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Sprays, new { spray = new { productId = product, bedIds = new[] { bed } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync($"{Sprays}/{spray}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Waits, new { }, Ct)).StatusCode);
        using var robin = await foyer.SignInAsync("child-robin");
        var page = await robin.GetStringAsync("/potager/spray", Ct);
        Assert.Contains("No picking yet", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/spray/new", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/spray/delete", page, StringComparison.Ordinal);
        // A child picks, so the form tells them first.
        Assert.Contains("No picking until", await robin.GetStringAsync("/potager/harvests/new", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spray_is_recorded_by_a_plain_form()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, other) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = await ProductAsync(api, days: null);
        using var alex = await foyer.SignInAsync("alex");
        async Task<HttpResponseMessage> SendAsync(string days, string at) => await alex.PostAsync("/potager/spray/new", new FormUrlEncodedContent(new KeyValuePair<string, string>[]
        {
            new("__RequestVerificationToken", Token().Match(await alex.GetStringAsync("/potager/spray/new", Ct)).Groups[1].Value), new("_handler", "spray"), new("Form.Product", product), new("Form.Days", days), new("Form.At", at), new("beds", bed), new("beds", other),
        }), Ct);
        var at = DateTime.UtcNow.AddHours(10).AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
        using (var refused = await SendAsync("a few", at))
        {
            var said = await refused.Content.ReadAsStringAsync(Ct);
            Assert.Contains("Between 0 and 365", said, StringComparison.Ordinal);
            // What was ticked still is.
            Assert.Equal(2, Regex.Count(said, "name=\"beds\"[^>]* checked"));
        }

        using (var refused = await SendAsync("2", "")) Assert.Contains("Give a day and a time", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using var sent = await SendAsync("2", at);
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var page = await alex.GetStringAsync(sent.Headers.Location, Ct);
        Assert.Contains("Saved: Copper, Back fence, Trellis.", page, StringComparison.Ordinal);
        Assert.Contains("No picking until", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ready_to_pick_waits_until_the_labels_days_are_over()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var time = DateTime.UtcNow.AddHours(10).AddMinutes(-1).ToString("HH:mm", CultureInfo.InvariantCulture);
        (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "potager.ready", enabled = true, lead = new { daysBefore = 0, time } } } }, Ct)).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        var (bed, over) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        await api.PlantingAsync("Beans", over, 60, -3);
        var product = await ProductAsync(api);
        await SprayAsync(api, product, [bed]);
        // Four days ago, with three on the label: today's the first.
        await SprayAsync(api, product, [over], 4);
        Assert.Equal(1, await RunAsync<ReadyNotices>(foyer, n => n.RunOnceAsync(Ct)));
        Assert.Equal((0, 1), (await JobsAsync(api, "Pick tomatoes"), await JobsAsync(api, "Pick beans")));
        Assert.Contains((await api.ReadAsync($"/v1/calendar?first_day={Garden.Day(0)}&last_day={Garden.Day(10)}")).All("entries"), e => ((string)e!["title"]!, (string)e["firstDay"]!) == ("The label's days are over", Garden.Day(4)));
    }

    [Fact]
    public async Task Whats_ready_in_mise_by_someones_own_note_is_left_and_said()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        await PickAsync(api, await api.PlantingAsync("Tomatoes", bed, 60, -2), pantry: true);
        var item = (await api.ReadAsync("/mise/v1/pantry-items")).All("items").Single(i => (string)i!["location"]! == "PANTRY_LOCATION_GARDEN")!;
        (await api.PutAsJsonAsync("/mise/v1/pantry-items/" + (string)item["id"]!, new { name = "Tomatoes", location = "PANTRY_LOCATION_GARDEN", note = "By the gate", inSeason = true }, Ct)).EnsureSuccessStatusCode();
        var spray = await SprayAsync(api, await ProductAsync(api), [bed]);
        Assert.Equal("Mise may still list tomatoes as ready in the garden.", (string)spray["pantryNote"]!);
        Assert.True((bool)(await api.ReadAsync("/mise/v1/pantry-items")).All("items").Single(i => (string)i!["id"]! == (string)item["id"]!)!["inSeason"]!);
    }

    /// <summary>Everywhere that says what's ready, on the day it is: the API, the pages, home, the calendar, search, what people are told and Mise.</summary>
    [Theory, InlineData(3), InlineData(null)]
    public async Task What_a_spray_is_in_the_way_of_is_nowhere_said_to_be_ready(int? days)
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var time = DateTime.UtcNow.AddHours(10).AddMinutes(-1).ToString("HH:mm", CultureInfo.InvariantCulture);
        (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "potager.ready", enabled = true, lead = new { daysBefore = 0, time } } } }, Ct)).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        await api.AreaAsync();
        var bed = await api.BedAsync();
        await api.AddAsync($"/potager/v1/beds/{bed}:place", new { widthCm = 200, lengthCm = 100, placement = new { xCm = 300, yCm = 300 }, revision = (string)(await api.ReadAsync("/potager/v1/garden")).All("beds").Single()!["revision"]! });
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        async Task<string> SaidAsync()
        {
            List<string> said = [];
            foreach (var path in (string[])["/potager/v1/garden", "/potager/v1/beds", "/potager/v1/beds/" + bed, "/potager/v1/plantings", "/potager/v1/jobs", "/v1/attention", $"/v1/calendar?first_day={Garden.Day(0)}&last_day={Garden.Day(1)}"]) said.Add($"{path} {(await api.ReadAsync(path)).ToJsonString()}");
            said.Add("search " + (await api.AddAsync("/v1/search", new { q = "tomatoes" })).ToJsonString());
            foreach (var path in (string[])["/", "/calendar", "/potager/garden", "/potager/beds/" + bed, "/potager/plantings/" + planting, "/potager/jobs", "/potager/harvests/new"]) said.Add($"{path} {await alex.GetStringAsync(path, Ct)}");
            // The page with nothing to do says what jobs there are.
            return string.Join("\n", said).Replace("what's ready to pick, and", "", StringComparison.Ordinal).Replace("what&#x27;s ready to pick, and", "", StringComparison.Ordinal);
        }

        Regex ready = new("ready to pick|\"ready\":true|MARK_READY|Pick tomatoes|Tomatoes ready|Ready (from|since)", RegexOptions.IgnoreCase);
        // First that each of them would be caught.
        Assert.Equal(6, ready.Matches(await SaidAsync()).Select(m => m.Value.ToUpperInvariant()).Select(m => m.StartsWith("READY ", StringComparison.Ordinal) && !m.EndsWith("PICK", StringComparison.Ordinal) ? "READY FROM" : m).Distinct().Count());

        await SprayAsync(api, await ProductAsync(api, days: days), [bed], unsaid: days is null);
        var now = await SaidAsync();
        foreach (var line in now.Split('\n')) Assert.DoesNotMatch(ready, line);
        Assert.Contains(days is null ? "Tomatoes: check the label before picking" : "No picking until", now, StringComparison.Ordinal);
        Assert.Contains("Tomatoes: not to be picked yet", now, StringComparison.Ordinal);
        await RunAsync<ReadyNotices>(foyer, n => n.RunOnceAsync(Ct));
        Assert.All(foyer.Pushes.Sent, p => Assert.DoesNotMatch(ready, p.Notice.Title));
        await PickAsync(api, planting, pantry: true);
        Assert.DoesNotContain((await api.ReadAsync("/mise/v1/pantry-items")).All("items"), i => ((string)i!["name"]!).StartsWith("Tomato", StringComparison.OrdinalIgnoreCase) && (bool?)i["inSeason"] == true);
    }

    [Fact, Setting("potager.spray_waits")]
    public async Task Tell_me_when_waits_as_long_as_the_home_has_it_from_the_next_time_its_asked()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        async Task<double> DaysAsync() => (DateTimeOffset.Parse((string)(await api.AddAsync(Waits, new { }))["until"]!, System.Globalization.CultureInfo.InvariantCulture) - DateTimeOffset.UtcNow).TotalDays;
        Assert.Equal(14, await DaysAsync(), 0.01);
        (await api.PutAsJsonAsync("/v1/settings/potager.spray_waits", new { value = "5" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var asked = Assert.Single((await api.ReadAsync("/potager/v1/spray-outlook")).All("waits"))!;
        Assert.Equal(14, (DateTimeOffset.Parse((string)asked["until"]!, System.Globalization.CultureInfo.InvariantCulture) - DateTimeOffset.UtcNow).TotalDays, 0.01);
        Assert.Equal(5, await DaysAsync(), 0.01);
    }

    [Fact]
    public async Task Nobody_is_told_of_a_window_who_didnt_ask_and_asked_once_is_told_once()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        // The clock on the wall is anything when this runs, so what's told is the rule's own test, and here it's who and how often.
        (foyer.Weather.Rain, foyer.Weather.Gust) = (0, 15);
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.ReadAsync("/potager/v1/spray-outlook"))["weatherAsOf"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        Assert.Equal(0, await RunAsync<SprayNotices>(foyer, n => n.RunOnceAsync(Ct)));

        var product = await ProductAsync(api);
        var wait = await api.AddAsync(Waits, new { productId = product });
        Assert.Equal((string)wait["id"]!, (string)(await api.AddAsync(Waits, new { productId = product }))["id"]!);
        await api.AddAsync(Waits, new { });
        await api.AddAsync(Waits, new { });
        Assert.Equal(2, (await api.ReadAsync("/potager/v1/spray-outlook")).All("waits").Count);
        var told = await RunAsync<SprayNotices>(foyer, n => n.RunOnceAsync(Ct));
        Assert.Contains(told, (int[])[0, 2]);
        Assert.Equal(told == 0 ? 2 : 0, (await api.ReadAsync("/potager/v1/spray-outlook")).All("waits").Count);
        if (told > 0) Assert.Equal(0, await RunAsync<SprayNotices>(foyer, n => n.RunOnceAsync(Ct)));

        // Sprayed, there's nothing to wait for.
        await api.AddAsync(Waits, new { productId = product });
        await SprayAsync(api, product, [await api.BedAsync()]);
        Assert.Empty((await api.ReadAsync("/potager/v1/spray-outlook")).All("waits"));
    }

    private static async Task<int> RunAsync<T>(Arrangement foyer, Func<T, Task<int>> run) where T : notnull
    {
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<T>());
    }
}
