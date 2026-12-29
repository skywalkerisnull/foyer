using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Potager.Data;
using Potager.Notifications;

namespace Potager.IntegrationTests;

/// <summary>What's put right, moved or recorded after a spray, and what comes late.</summary>
public sealed partial class SprayDiaryTests
{
    private static async Task DaysAsync(HttpClient api, int? days)
    {
        var product = (await api.ReadAsync(Products)).All("products").Single()!;
        product["withholdingDays"] = days;
        (await api.PutAsJsonAsync($"{Products}/{(string)product["id"]!}", product, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task ChangeAsync(HttpClient api, string planting, Action<JsonNode> change)
    {
        var its = (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == planting)!;
        change(its);
        (await api.PutAsJsonAsync("/potager/v1/plantings/" + planting, its, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task<string> WarnedAsync(HttpClient api, object harvest, bool pantry = false)
    {
        var picked = await api.AddAsync(Harvests, new { harvest, putInPantry = pantry });
        if (pantry) Assert.Equal("PANTRY_UNSPECIFIED", (string?)picked["pantry"] ?? "PANTRY_UNSPECIFIED");
        return (string?)picked["harvest"]!["sprayWarning"] ?? "";
    }

    [Fact]
    public async Task A_sprayed_trees_days_hold_whatever_is_recorded_there_afterwards()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var tree = await api.BedAsync(also: new { name = "Corner tree", kind = "BED_KIND_TREE" });
        var lemon = await api.PlantAsync("Beans");
        await SprayAsync(api, await ProductAsync(api, days: 14), [tree], 2);

        // Nobody has said where it's from, so it may be that tree, and it stays out of the pantry.
        Assert.StartsWith("It doesn't say where from, and Corner tree was sprayed ", await WarnedAsync(api, new { plantId = lemon, amount = 1, unit = "HARVEST_UNIT_KILOGRAM" }, pantry: true), StringComparison.Ordinal);
        // Named, it's plainly so, and the harvest says which.
        var named = (await api.AddAsync(Harvests, new { harvest = new { plantId = lemon, treeId = tree, amount = 1, unit = "HARVEST_UNIT_KILOGRAM" } }))["harvest"]!;
        Assert.Equal(("Corner tree", tree), ((string)named["bedName"]!, (string)named["treeId"]!));
        Assert.StartsWith("Picked too early", (string)named["sprayWarning"]!, StringComparison.Ordinal);
        Assert.Equal(["tree_id"], await (await api.PostAsJsonAsync(Harvests, new { harvest = new { plantId = lemon, treeId = await api.BedAsync(), amount = 1, unit = "HARVEST_UNIT_EACH" } }, Ct)).RefusedAsync());
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains($"<option value=\"{tree}\"", await alex.GetStringAsync("/potager/harvests/new", Ct), StringComparison.Ordinal);

        // Recorded there from today, it's still the tree that was sprayed.
        var planting = await api.PlantingAsync("Beans", tree, 0, 0);
        Assert.StartsWith("No picking until", await SaysAsync(api, planting), StringComparison.Ordinal);
        Assert.StartsWith("Picked too early", await WarnedAsync(api, new { plantingId = planting, amount = 1, unit = "HARVEST_UNIT_KILOGRAM" }, pantry: true), StringComparison.Ordinal);
        Assert.Equal(["", planting], (await api.ReadAsync(Sprays)).All("noPicking").Select(h => (string)h!["plantingId"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task What_grows_under_a_sprayed_tree_isnt_the_tree()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var tree = await api.BedAsync(also: new { name = "Corner tree", kind = "BED_KIND_TREE" });
        await SprayAsync(api, await ProductAsync(api, days: 14), [tree], 2);
        var under = await api.PlantingAsync("Lettuce", tree, 30, 0);

        // The tree's own fruit isn't recorded as growing anywhere, so it's held, and stays out of the pantry.
        var beans = await api.PlantAsync("Beans");
        Assert.StartsWith("It doesn't say where from, and Corner tree was sprayed ", await WarnedAsync(api, new { plantId = beans, amount = 1, unit = "HARVEST_UNIT_KILOGRAM" }, pantry: true), StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{tree}\"", await alex.GetStringAsync("/potager/harvests/new", Ct), StringComparison.Ordinal);
        async Task<string> TreeAsync() => (string?)(await api.ReadAsync("/potager/v1/beds/" + tree))["bed"]!["noPicking"] ?? "";
        Assert.StartsWith("No picking until", await TreeAsync(), StringComparison.Ordinal);
        // What's growing in a box is from the box.
        await api.PlantingAsync("Basil", await api.BedAsync("Box"), 30, 0);
        Assert.Equal("", await WarnedAsync(api, new { plantId = await api.PlantAsync("Basil"), amount = 1, unit = "HARVEST_UNIT_BUNCH" }));

        // Neither the day that's finished, nor calling the tree a bed, takes it off.
        await api.AddAsync($"/potager/v1/plantings/{under}:finish", new { outcome = "OUTCOME_WELL" });
        Assert.StartsWith("No picking until", await TreeAsync(), StringComparison.Ordinal);
        var its = (await api.ReadAsync("/potager/v1/beds/" + tree))["bed"]!;
        its["kind"] = "BED_KIND_BED";
        (await api.PutAsJsonAsync("/potager/v1/beds/" + tree, its, Ct)).EnsureSuccessStatusCode();
        Assert.StartsWith("No picking until", await TreeAsync(), StringComparison.Ordinal);
        Assert.StartsWith("Picked too early", await WarnedAsync(api, new { plantId = beans, treeId = tree, amount = 1, unit = "HARVEST_UNIT_EACH" }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spray_recorded_late_finds_what_was_there_that_day()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, other) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        var (tomatoes, basil) = (await api.PlantingAsync("Tomatoes", bed, 60, 10), await api.PlantingAsync("Basil", other, 60, 10));
        await ChangeAsync(api, tomatoes, p => (p["bedId"], p["movedOn"]) = (other, Garden.Day(-2)));
        await ChangeAsync(api, basil, p => (p["bedId"], p["movedOn"]) = (bed, Garden.Day(-2)));
        await SprayAsync(api, await ProductAsync(api, days: 20), [bed], 4);
        Assert.StartsWith("No picking until", await SaysAsync(api, tomatoes), StringComparison.Ordinal);
        Assert.Equal("", await SaysAsync(api, basil));

        // Nor does it catch up with what moved in when that's next changed.
        await ChangeAsync(api, basil, p => p["note"] = "Pinched out");
        Assert.Equal("", await SaysAsync(api, basil));
        // A start put later doesn't take the warning off what was recorded as sprayed.
        await ChangeAsync(api, tomatoes, p => p["startedOn"] = Garden.Day(-1));
        Assert.StartsWith("No picking until", await SaysAsync(api, tomatoes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_move_is_dated_by_when_it_moved()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, other) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        await SprayAsync(api, await ProductAsync(api, days: 20), [bed], 4);
        async Task<JsonNode> SaveAsync(string planting, string to, string? on = null, bool always = false)
        {
            using var answer = await SendAsync(planting, to, on, always);
            Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
            return JsonNode.Parse(await answer.Content.ReadAsStringAsync(Ct))!;
        }

        async Task<HttpResponseMessage> SendAsync(string planting, string to, string? on, bool always)
        {
            var its = (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == planting)!;
            (its["bedId"], its["alwaysThere"]) = (to, always);
            if (on is not null) its["movedOn"] = on;
            return await api.PutAsJsonAsync("/potager/v1/plantings/" + planting, its, Ct);
        }

        // Moved in the day before that was sprayed, and written down today.
        Assert.StartsWith("No picking until", (string)(await SaveAsync(await api.PlantingAsync("Tomatoes", other, 60, 0), bed, Garden.Day(-5)))["noPicking"]!, StringComparison.Ordinal);
        // The day after: it wasn't there yet.
        var after = await api.PlantingAsync("Basil", other, 60, 0);
        Assert.Equal("", (string?)(await SaveAsync(after, bed, Garden.Day(-3)))["movedSays"] ?? "");
        Assert.Equal("", await SaysAsync(api, after));
        // And then it turns out it had always been: only ever more is held.
        Assert.StartsWith("No picking until", (string)(await SaveAsync(after, bed, always: true))["noPicking"]!, StringComparison.Ordinal);
        Assert.Equal(["moved_on"], await (await SendAsync(after, bed, Garden.Day(0), false)).RefusedAsync());

        // Nobody said: in both since it went in, and the answer says so.
        var unsaid = await SaveAsync(await api.PlantingAsync("Lettuce", other, 60, 0), bed);
        Assert.StartsWith("No picking until", (string)unsaid["noPicking"]!, StringComparison.Ordinal);
        Assert.StartsWith("Nobody said when it moved, so it counts as in both Trellis and Back fence from ", (string)unsaid["movedSays"]!, StringComparison.Ordinal);

        // Always there is since it last moved, however many beds were named by mistake.
        var third = await api.BedAsync("Third");
        var moved = await api.PlantingAsync("Carrots", bed, 60, 0);
        await SaveAsync(moved, other, Garden.Day(-10));
        await SaveAsync(moved, third, always: true);
        await SprayAsync(api, await ProductAsync(api, "Soap", 30), [third], 12);
        var soap = (await api.ReadAsync(Sprays)).All("sprays").First(s => (string)s!["productName"]! == "Soap")!;
        Assert.DoesNotContain(moved, soap["plantingIds"]?.AsArray().Select(p => (string)p!) ?? []);
        Assert.Equal(["moved_on"], await (await SendAsync(moved, bed, Garden.Day(-11), false)).RefusedAsync());
        Assert.Equal(["moved_on"], await (await SendAsync(moved, bed, Garden.Day(1), false)).RefusedAsync());
        Assert.Equal(["moved_on"], await (await SendAsync(moved, bed, Garden.Day(-1), true)).RefusedAsync());

        // By the page, as a plain form.
        using var alex = await foyer.SignInAsync("alex");
        async Task<string> PressAsync(string planting, params (string Name, string Value)[] said)
        {
            var page = await alex.GetStringAsync("/potager/plantings/" + planting, Ct);
            Assert.Contains($"name=\"Form.Moved\" value=\"{Garden.Day(0)}\"", page, StringComparison.Ordinal);
            var revision = WebUtility.HtmlDecode(Regex.Match(page, "name=\"Form.Revision\" value=\"([^\"]*)\"").Groups[1].Value);
            var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value, ["_handler"] = "planting", ["Form.Revision"] = revision, ["Form.Bed"] = bed, ["Form.Started"] = Garden.Day(-60) };
            foreach (var (name, value) in said) form[name] = value;
            using var sent = await alex.PostAsync("/potager/plantings/" + planting, new FormUrlEncodedContent(form), Ct);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            return await SaysAsync(api, planting);
        }

        Assert.Equal("", await PressAsync(await api.PlantingAsync("Zucchini", other, 60, 0), ("Form.Moved", Garden.Day(0))));
        Assert.StartsWith("No picking until", await PressAsync(await api.PlantingAsync("Beans", other, 60, 0), ("Form.Moved", Garden.Day(0)), ("Form.Always", "true")), StringComparison.Ordinal);
        // Saved with today left in, for a move in the days before: its page still has the day, to be put right.
        var late = await api.PlantingAsync("Silverbeet", other, 60, 0);
        Assert.Equal("", await PressAsync(late, ("Form.Moved", Garden.Day(0))));
        Assert.Matches($"name=\"Form.Last\" value=\"{Garden.Day(0)}\"", await alex.GetStringAsync("/potager/plantings/" + late, Ct));
        Assert.StartsWith("No picking until", await PressAsync(late, ("Form.WasLast", Garden.Day(0)), ("Form.Last", Garden.Day(-5))), StringComparison.Ordinal);
        Assert.Equal(Garden.Day(-5), (string)(await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == late)!["lastMovedOn"]!);
        Assert.Equal(["moved_on"], await (await SendAsync(late, bed, Garden.Day(-61), false)).RefusedAsync());
        // One left open since before it was asked says neither.
        Assert.StartsWith("No picking until", await PressAsync(await api.PlantingAsync("Pumpkins", other, 60, 0)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Days_taken_off_a_product_are_asked_about_too_and_only_once()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = await ProductAsync(api, days: 1);
        var spray = (string)(await SprayAsync(api, product, [bed], 5))["id"]!;
        Assert.Equal("", await SaysAsync(api, planting));
        await DaysAsync(api, null);
        Assert.Contains("check the label before picking", await SaysAsync(api, planting), StringComparison.Ordinal);
        async Task<bool> AskedAsync() => (bool?)(await api.ReadAsync(Sprays)).All("sprays").Single()!["askedToCheck"] ?? false;
        Assert.True(await AskedAsync());
        using var alex = await foyer.SignInAsync("alex");
        async Task SayAsync(string wrong)
        {
            var page = await alex.GetStringAsync("/potager/spray/products/" + product, Ct);
            Assert.Contains("Was this wrong before too?", page, StringComparison.Ordinal);
            Assert.Contains("Yes, its label doesn", page, StringComparison.Ordinal);
            using var sent = await alex.PostAsync("/potager/spray/products/days", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(page).Groups[1].Value), new("id", product), new("days", ""), new("sprays", spray), new("wrong", wrong)]), Ct);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            Assert.False(await AskedAsync());
        }

        await SayAsync("false");
        Assert.Equal("", await SaysAsync(api, planting));

        // Answered, it isn't asked again when something else about it is changed.
        async Task NoteAsync(string note)
        {
            var its = (await api.ReadAsync(Products)).All("products").Single()!;
            its["note"] = note;
            (await api.PutAsJsonAsync($"{Products}/{product}", its, Ct)).EnsureSuccessStatusCode();
        }

        await NoteAsync("On the top shelf");
        Assert.False(await AskedAsync());
        await DaysAsync(api, 14);
        (await api.PostAsJsonAsync($"{Products}/{product}:correctDays", new { sprayIds = new[] { spray }, wereWrong = false, withholdingDays = 14 }, Ct)).EnsureSuccessStatusCode();
        await NoteAsync("On the bottom shelf");
        Assert.Null((await api.ReadAsync(Sprays)).All("sprays").Single()!["askedDays"]);

        // Yes: nobody knows them for that one either.
        await DaysAsync(api, null);
        await SayAsync("true");
        Assert.Contains("check the label before picking", await SaysAsync(api, planting), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Days_put_right_are_asked_about_for_what_was_sprayed_before()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        // None by mistake, for a label that says fourteen.
        var product = await ProductAsync(api, days: 0);
        var (old, lately) = ((string)(await SprayAsync(api, product, [bed], 30))["id"]!, (string)(await SprayAsync(api, product, [bed], 5))["id"]!);
        Assert.Equal("", await SaysAsync(api, planting));
        await DaysAsync(api, 14);
        // The longer goes until somebody says.
        Assert.StartsWith("No picking until", await SaysAsync(api, planting), StringComparison.Ordinal);
        async Task<JsonNode> OneAsync(string id) => (await api.ReadAsync(Sprays)).All("sprays").Single(s => (string)s!["id"]! == id)!;
        Assert.Equal((14, 0), ((int)(await OneAsync(lately))["askedDays"]!, (int?)(await OneAsync(lately))["withholdingDays"] ?? 0));
        // What's long over by either isn't asked about, and says it was sprayed with others.
        Assert.Null((await OneAsync(old))["askedDays"]);

        var correct = $"{Products}/{product}:correctDays";
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(correct, new { sprayIds = new[] { lately }, wereWrong = false, withholdingDays = 14 }, Ct)).StatusCode);
        Assert.Equal(["withholding_days"], await (await api.PostAsJsonAsync(correct, new { sprayIds = new[] { lately }, wereWrong = true, withholdingDays = 7 }, Ct)).RefusedAsync());

        // By the page, as a plain form.
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Were they wrong before too?", await alex.GetStringAsync("/potager/spray", Ct), StringComparison.Ordinal);
        async Task<string> SayAsync(string wrong)
        {
            var page = await alex.GetStringAsync("/potager/spray/products/" + product, Ct);
            Assert.Contains("Was this wrong before too?", page, StringComparison.Ordinal);
            using var sent = await alex.PostAsync("/potager/spray/products/days", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(page).Groups[1].Value), new("id", product), new("days", Regex.Match(page, "name=\"days\" value=\"(\\d+)\"").Groups[1].Value), new("sprays", lately), new("wrong", wrong)]), Ct);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            return await alex.GetStringAsync(sent.Headers.Location, Ct);
        }

        var said = await SayAsync("true");
        Assert.DoesNotContain("Was this wrong before too?", said, StringComparison.Ordinal);
        Assert.Contains("Sprayed with other days", said, StringComparison.Ordinal);
        Assert.Equal((14, null), ((int)(await OneAsync(lately))["withholdingDays"]!, (int?)(await OneAsync(lately))["askedDays"]));

        // Shorter, it's asked as well; and no leaves it as it was.
        await DaysAsync(api, 1);
        Assert.StartsWith("No picking until", await SaysAsync(api, planting), StringComparison.Ordinal);
        await SayAsync("false");
        Assert.StartsWith("No picking until", await SaysAsync(api, planting), StringComparison.Ordinal);
        Assert.Equal(14, (int)(await OneAsync(lately))["withholdingDays"]!);
    }

    [Fact]
    public async Task One_that_waited_is_kept_when_its_refused_and_a_bed_thats_gone_doesnt_lose_the_other()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, gone) = (await api.BedAsync(), await api.BedAsync("Trellis"));
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var product = await ProductAsync(api);
        using var alex = await foyer.SignInAsync("alex");
        var token = Token().Match(await alex.GetStringAsync("/potager/spray/new", Ct)).Groups[1].Value;
        async Task<string> SendAsync(params string[] beds)
        {
            var form = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token), new("_handler", "spray"), new("Form.Id", Guid.NewGuid().ToString()), new("Form.Product", product), new("Form.At", DateTime.UtcNow.AddHours(10).AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)) };
            form.AddRange(beds.Select(b => new KeyValuePair<string, string>("beds", b)));
            using var answer = await alex.SendAsync(new(HttpMethod.Post, "/potager/spray/new") { Content = new FormUrlEncodedContent(form), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
            Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
            return answer.Headers.Location!.ToString();
        }

        (await api.DeleteAsync("/potager/v1/beds/" + gone, Ct)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("error=", await SendAsync(bed, gone), StringComparison.Ordinal);
        var saved = Assert.Single((await api.ReadAsync(Sprays)).All("sprays"))!;
        Assert.Equal(("Back fence", "Something else that was sprayed has been removed since."), ((string)saved["where"]!, (string)saved["note"]!));
        // What was moved out of one before that was removed is found all the same.
        var emptied = await api.BedAsync("Emptied");
        var moved = await api.PlantingAsync("Basil", emptied, 60, 0);
        await ChangeAsync(api, moved, p => (p["bedId"], p["movedOn"]) = (bed, Garden.Day(0)));
        (await api.DeleteAsync("/potager/v1/beds/" + emptied, Ct)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("error=", await SendAsync(emptied), StringComparison.Ordinal);
        Assert.Contains((await api.ReadAsync(Sprays)).All("sprays"), s => s!["plantingIds"]!.AsArray().Select(p => (string)p!).SequenceEqual([moved]));
        // Nothing left of it, or something else wrong: it stays on the phone.
        foreach (var refused in new[] { await SendAsync(gone), await SendAsync() }) Assert.Matches("error=.+&keep=1", refused);
        Assert.Equal(2, (await api.ReadAsync(Sprays)).All("sprays").Count());
    }

    [Fact]
    public async Task The_same_id_with_other_beds_or_another_time_isnt_the_same_spray()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, other, id, at) = (await api.BedAsync(), await api.BedAsync("Trellis"), Guid.NewGuid(), Moment(1));
        var (tomatoes, basil) = (await api.PlantingAsync("Tomatoes", bed, 60, 10), await api.PlantingAsync("Basil", other, 60, 10));
        var product = await ProductAsync(api);
        Task<HttpResponseMessage> SendAsync(string[] beds, string[]? plantings = null, string? when = null) => api.PostAsJsonAsync(Sprays, new { spray = new { id, productId = product, bedIds = beds, plantingIds = plantings ?? [], sprayedAt = when ?? at } }, Ct);
        (await SendAsync([bed])).EnsureSuccessStatusCode();
        (await SendAsync([bed])).EnsureSuccessStatusCode();
        // What was in the bed is the bed's, named or not.
        (await SendAsync([bed], [tomatoes])).EnsureSuccessStatusCode();
        foreach (var another in new[] { SendAsync([other]), SendAsync([bed, other]), SendAsync([bed], [basil]), SendAsync([], [tomatoes, basil]), SendAsync([bed], when: Moment(2)) }) Assert.Equal(["id"], await (await another).RefusedAsync());
        // One removed since went from the spray too.
        (await api.DeleteAsync("/potager/v1/plantings/" + tomatoes, Ct)).EnsureSuccessStatusCode();
        (await SendAsync([bed], [tomatoes])).EnsureSuccessStatusCode();

        // A time without its offset is a guess, and so is a day by itself.
        foreach (var when in new[] { "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd" }) Assert.Equal(["sprayed_at"], await (await api.PostAsJsonAsync(Sprays, new { spray = new { productId = product, bedIds = new[] { bed }, sprayedAt = DateTime.UtcNow.AddDays(-1).ToString(when, CultureInfo.InvariantCulture) } }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task What_was_finished_before_isnt_what_was_picked()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        await SprayAsync(api, await ProductAsync(api, days: null), [bed], 10, unsaid: true);
        await api.AddAsync($"/potager/v1/plantings/{planting}:finish", new { outcome = "OUTCOME_WELL", finishedOn = Garden.Day(-3) });
        async Task<string> OnAsync(int day) => await WarnedAsync(api, new { plantId = await api.PlantAsync("Tomatoes"), amount = 1, unit = "HARVEST_UNIT_KILOGRAM", pickedOn = Garden.Day(day) });
        Assert.Contains("check the label", await OnAsync(-3), StringComparison.Ordinal);
        Assert.Equal("", await OnAsync(-2));
    }

    [Fact]
    public async Task Ready_to_pick_is_taken_back_when_the_label_has_to_be_looked_at()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var time = DateTime.UtcNow.AddHours(10).AddMinutes(-1).ToString("HH:mm", CultureInfo.InvariantCulture);
        (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "potager.ready", enabled = true, lead = new { daysBefore = 0, time } } } }, Ct)).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        var bed = await api.BedAsync();
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        Assert.Equal(1, await RunAsync<ReadyNotices>(foyer, n => n.RunOnceAsync(Ct)));
        async Task<int> ListedAsync()
        {
            await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
            await using var ask = data.CreateCommand("SELECT count(*) FROM home.notices WHERE about LIKE 'planting:%'");
            return Convert.ToInt32(await ask.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
        }

        Assert.Equal(1, await ListedAsync());
        await SprayAsync(api, await ProductAsync(api, days: null), [bed], unsaid: true);
        Assert.Equal(0, await ListedAsync());
    }

    [Fact]
    public async Task Removing_a_spray_asks_first()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var bed = await api.BedAsync();
        await api.PlantingAsync("Tomatoes", bed, 60, 0);
        var spray = (string)(await SprayAsync(api, await ProductAsync(api), [bed]))["id"]!;
        using var alex = await foyer.SignInAsync("alex");
        var diary = await alex.GetStringAsync("/potager/spray", Ct);
        Assert.DoesNotContain("action=\"/potager/spray/delete\"", diary, StringComparison.Ordinal);
        Assert.Contains($"/potager/spray/{spray}/remove", diary, StringComparison.Ordinal);
        var remove = await alex.GetStringAsync($"/potager/spray/{spray}/remove", Ct);
        Assert.Contains("That goes with it.", remove, StringComparison.Ordinal);
        Assert.Matches("Back fence, (today|yesterday), [A-Z]", remove);
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.NotEqual(HttpStatusCode.OK, (await robin.GetAsync($"/potager/spray/{spray}/remove", Ct)).StatusCode);
    }

    [Fact]
    public async Task Jobs_and_a_bare_tree_can_be_marked_by_a_phone()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var (bed, tree) = (await api.BedAsync(), await api.BedAsync(also: new { name = "Corner tree", kind = "BED_KIND_TREE" }));
        var planting = await api.PlantingAsync("Tomatoes", bed, 60, 0);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains($"data-picks=\"{planting} {bed}\"", await alex.GetStringAsync("/potager/jobs", Ct), StringComparison.Ordinal);
        Assert.Contains($"data-picks=\" {tree}\"", await alex.GetStringAsync("/potager/beds/" + tree, Ct), StringComparison.Ordinal);
    }
}
