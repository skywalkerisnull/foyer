using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Potager.Notifications;

namespace Potager.IntegrationTests;

/// <summary>Lawns, hedges and the home's own chores.</summary>
public sealed class ChoreTests(Services services)
{
    private const string Grounds = "/potager/v1/grounds", Chores = "/potager/v1/chores", Records = "/potager/v1/chore-records", Jobs = "/potager/v1/jobs", Products = "/potager/v1/spray-products", Sprays = "/potager/v1/sprays";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static object Every(int count, string unit = "WEEKS", int[]? months = null) => new { repeat = new { every = new { count, unit = "EVERY_UNIT_" + unit }, months = months ?? [] } };
    private static async Task<string> LawnAsync(HttpClient api, string name = "Back lawn", string kind = "LAWN") => (string)(await api.AddAsync(Grounds, new { kind = "GROUND_KIND_" + kind, name }))["id"]!;
    private static async Task<JsonNode> MowAsync(HttpClient api, string lawn, string next = "", object? when = null, string[]? days = null) =>
        await api.AddAsync(Chores, new { kind = "CHORE_KIND_MOW", about = new { groundId = lawn }, when = when ?? Every(2), nextDue = next, daysWanted = days ?? [] });
    private static async Task<JsonNode> OneAsync(HttpClient api, JsonNode chore) => (await api.ReadAsync(Chores + "?over=true")).All("chores").Single(c => (string)c!["id"]! == (string)chore["id"]!)!;
    private static async Task<List<JsonNode>> JobsAsync(HttpClient api, string kind = "CHORE") => [.. (await api.ReadAsync(Jobs)).All("jobs").Where(j => (string)j!["kind"]! == "JOB_KIND_" + kind).Select(j => j!)];
    private static string At(JsonNode chore, string does = "") => $"{Chores}/{(string)chore["id"]!}{does}";

    private static async Task<int> TellAsync(Arrangement foyer)
    {
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChoreNotices>().RunOnceAsync(Ct);
    }

    [Fact]
    public async Task A_lawn_is_drawn_or_only_named_and_is_never_a_bed()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await LawnAsync(api);
        var area = await api.AreaAsync();
        var lawn = await api.AddAsync(Grounds, new { kind = "GROUND_KIND_LAWN", name = "Side lawn", place = new { x1Cm = 500, y1Cm = 400, x2Cm = 100, y2Cm = 100 } });
        Assert.Equal(("About 12 m²", area), ((string)lawn["size"]!, (string)lawn["place"]!["areaId"]!));
        var hedge = await api.AddAsync(Grounds, new { kind = "GROUND_KIND_HEDGE", name = "Front hedge", lengthCm = 650, place = new { areaId = area, x1Cm = 0, y1Cm = 0, x2Cm = 600, y2Cm = 0 } });
        Assert.Equal("6.5 m long", (string)hedge["size"]!);
        Assert.Equal(["Back lawn", "Front hedge", "Side lawn"], (await child.ReadAsync(Grounds)).All("grounds").Select(g => (string)g!["name"]!));
        Assert.Empty((await api.ReadAsync("/potager/v1/beds")).All("beds"));

        Assert.Equal(["name"], await (await api.PostAsJsonAsync(Grounds, new { kind = "GROUND_KIND_LAWN", name = "side  LAWN" }, Ct)).RefusedAsync());
        Assert.Equal(["place.x2_cm"], await (await api.PostAsJsonAsync(Grounds, new { kind = "GROUND_KIND_LAWN", name = "Off", place = new { x1Cm = 0, y1Cm = 0, x2Cm = 1000, y2Cm = 50 } }, Ct)).RefusedAsync());
        Assert.Equal(["place.round"], await (await api.PostAsJsonAsync(Grounds, new { kind = "GROUND_KIND_HEDGE", name = "Ring", place = new { x1Cm = 0, y1Cm = 0, x2Cm = 100, y2Cm = 50, round = true } }, Ct)).RefusedAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Grounds, new { kind = "GROUND_KIND_LAWN", name = "Mine" }, Ct)).StatusCode);

        // The map isn't made smaller, or taken away, under them.
        Assert.Equal(["width_cm"], await (await api.PutAsJsonAsync("/potager/v1/areas/" + area, new { name = "Garden", widthCm = 400, lengthCm = 600 }, Ct)).RefusedAsync());
        Assert.Equal(["id"], await (await api.DeleteAsync("/potager/v1/areas/" + area, Ct)).RefusedAsync());

        // Changed since it was opened, the later save is refused.
        lawn["round"] = null;
        lawn["note"] = "Buffalo";
        (await api.PutAsJsonAsync($"{Grounds}/{(string)lawn["id"]!}", lawn, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync($"{Grounds}/{(string)lawn["id"]!}", lawn, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task Mown_it_comes_round_again_and_undone_its_due_as_it_was()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var mow = await MowAsync(api, await LawnAsync(api), Garden.Day(0));
        Assert.Equal(("Mow Back lawn", Garden.Day(0), "Every 2 weeks"), ((string)mow["title"]!, (string)mow["nextDue"]!, (string)mow["howOften"]!));
        var job = Assert.Single(await JobsAsync(child));
        Assert.Equal(("Mow Back lawn", "CHORE_KIND_MOW", "Due today"), ((string)job["title"]!, (string)job["choreKind"]!, (string)job["detail"]!));

        // A child may say it's done. Twice is once.
        for (var i = 0; i < 2; i++) await child.AddAsync($"{Jobs}/{(string)job["id"]!}:done", new { });
        Assert.Empty(await JobsAsync(api));
        var done = Assert.Single((await api.ReadAsync(Jobs)).All("doneToday"))!;
        Assert.Equal("Mow Back lawn", (string)done["title"]!);
        var now = await OneAsync(api, mow);
        Assert.Equal((Garden.Day(14), "Last mowed today"), ((string)now["nextDue"]!, (string)now["last"]!));
        Assert.Single((await api.ReadAsync(Records)).All("records"));
        await child.AddAsync($"{Jobs}/{(string)job["id"]!}:undo", new { });
        Assert.Equal(Garden.Day(0), (string)(await OneAsync(api, mow))["nextDue"]!);

        // Somebody else's isn't a child's to take back, and setting one up isn't theirs either.
        await api.AddAsync(At(mow, ":finish"), new { doneOn = Garden.Day(-1) });
        var record = (string)(await child.ReadAsync(Records)).All("records").Single()!["id"]!;
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync($"{Records}/{record}", Ct)).StatusCode);
        foreach (var does in (string[])[":skip", ":putOff", ":book", ":cancelBooking"]) Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(At(mow, does), new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync(At(mow), Ct)).StatusCode);
        Assert.Equal(Garden.Day(13), (string)(await OneAsync(api, mow))["nextDue"]!);

        // Gone, what was done stays with the lawn.
        (await api.DeleteAsync(At(mow), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(("Mow Back lawn", null), ((string)Assert.Single((await api.ReadAsync(Records)).All("records"))!["title"]!, (string?)(await api.ReadAsync(Records)).All("records")[0]!["choreId"] is { Length: > 0 } id ? id : null));
    }

    [Fact]
    public async Task Skipped_put_off_booked_and_changed()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var mow = await MowAsync(api, await LawnAsync(api), Garden.Day(0));
        // Pressed twice, the next one isn't left out as well.
        for (var i = 0; i < 2; i++) await api.AddAsync(At(mow, ":skip"), new { due = Garden.Day(0) });
        Assert.Equal(Garden.Day(14), (string)(await OneAsync(api, mow))["nextDue"]!);
        var skipped = Assert.Single((await api.ReadAsync(Records)).All("records"))!;
        Assert.True((bool)skipped["skipped"]!);
        Assert.Equal("", (string?)(await OneAsync(api, mow))["last"] ?? "");

        var off = await api.AddAsync(At(mow, ":putOff"), new { to = Garden.Day(20) });
        Assert.Equal((Garden.Day(20), true), ((string)off["nextDue"]!, (bool)off["fixed"]!));
        Assert.Equal(["to"], await (await api.PostAsJsonAsync(At(mow, ":putOff"), new { to = Garden.Day(-1) }, Ct)).RefusedAsync());

        var booked = await api.AddAsync(At(mow, ":book"), new { booking = new { on = Garden.Day(3), from = "09:00", to = "11:00", who = "Green Edges", phone = "0400 000 000" } });
        Assert.Equal((Garden.Day(3), "Green Edges"), ((string)booked["nextDue"]!, (string)booked["booking"]!["who"]!));
        Assert.Equal(["booking.to"], await (await api.PostAsJsonAsync(At(mow, ":book"), new { booking = new { on = Garden.Day(3), from = "11:00", to = "09:00" } }, Ct)).RefusedAsync());
        var entry = Assert.Single((await api.ReadAsync($"/v1/calendar?first_day={Garden.Day(0)}&last_day={Garden.Day(10)}")).All("entries"), e => ((string)e!["title"]!).StartsWith("Mow", StringComparison.Ordinal))!;
        Assert.Equal(("Mow Back lawn, booked", Garden.Day(3)), ((string)entry["title"]!, (string)entry["firstDay"]!));
        Assert.Equal(Garden.Day(20), (string)(await api.AddAsync(At(mow, ":cancelBooking"), new { }))["nextDue"]!);

        // Another name leaves its day. Another "how often" works it out again.
        var now = await OneAsync(api, mow);
        now["name"] = "Mow and rake";
        var named = JsonNode.Parse(await (await api.PutAsJsonAsync(At(mow), now, Ct)).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(("Mow and rake: Back lawn", Garden.Day(20)), ((string)named["title"]!, (string)named["nextDue"]!));
        named["when"] = JsonNode.Parse("""{"repeat":{"every":{"count":3,"unit":"EVERY_UNIT_DAYS"}}}""");
        var often = JsonNode.Parse(await (await api.PutAsJsonAsync(At(mow), named, Ct)).Content.ReadAsStringAsync(Ct))!;
        // Counted from the one left out today.
        Assert.Equal(Garden.Day(3), (string)often["nextDue"]!);
    }

    [Fact]
    public async Task Once_and_only_when_needed()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var once = await api.AddAsync(Chores, new { kind = "CHORE_KIND_OWN", name = "Order mulch", when = new { once = Garden.Day(0) } });
        var needed = await api.AddAsync(Chores, new { kind = "CHORE_KIND_WEED", when = new { whenWanted = true } });
        Assert.Equal("Weed the garden", (string)needed["title"]!);
        Assert.Equal("Order mulch", (string)Assert.Single(await JobsAsync(api))["title"]!);
        await api.AddAsync(At(once, ":finish"), new { });
        Assert.Equal("Weed the garden", (string)Assert.Single((await api.ReadAsync(Chores)).All("chores"))!["title"]!);
        Assert.True((bool)(await OneAsync(api, once))["over"]!);
        // Wanted now, until it's done.
        await api.AddAsync(At(needed, ":putOff"), new { to = Garden.Day(0) });
        Assert.Single(await JobsAsync(api));
        await api.AddAsync(At(needed, ":finish"), new { });
        Assert.Empty(await JobsAsync(api));
        Assert.Equal("", (string?)(await OneAsync(api, needed))["nextDue"] ?? "");

        Assert.Equal(["name"], await (await api.PostAsJsonAsync(Chores, new { kind = "CHORE_KIND_OWN", when = new { whenWanted = true } }, Ct)).RefusedAsync());
        Assert.Equal(["when"], await (await api.PostAsJsonAsync(Chores, new { kind = "CHORE_KIND_MOW" }, Ct)).RefusedAsync());
        Assert.Equal(["when.repeat.every.count"], await (await api.PostAsJsonAsync(Chores, new { kind = "CHORE_KIND_MOW", when = Every(200) }, Ct)).RefusedAsync());
        Assert.Equal(["about"], await (await api.PostAsJsonAsync(Chores, new { kind = "CHORE_KIND_SPRAY", when = Every(8) }, Ct)).RefusedAsync());
    }

    [Fact]
    public async Task One_that_wants_a_dry_day_waits_for_it_and_one_they_chose_doesnt_move()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        await foyer.DryAsync(api);
        var lawn = await LawnAsync(api);
        // No rain is coming, so there's no day before any.
        var mow = await api.AddAsync(Chores, new { kind = "CHORE_KIND_FERTILISE", about = new { groundId = lawn }, when = Every(1, "DAYS", [Garden.Today.Month]), daysWanted = new[] { "DAY_WANTED_BEFORE_RAIN" } });
        Assert.Equal((Garden.Day(0), "There's no rain the day after. No day in the forecast suits yet."), ((string)mow["offeredOn"]!, (string)mow["says"]!));
        Assert.NotEqual("", (string)(await api.ReadAsync(Chores))["credit"]!);
        var dry = await MowAsync(api, lawn, Garden.Day(0), days: ["DAY_WANTED_DRY", "DAY_WANTED_NOT_WINDY"]);
        Assert.Equal((Garden.Day(0), ""), ((string)dry["offeredOn"]!, (string?)dry["says"] ?? ""));
    }

    [Fact]
    public async Task What_was_fertilised_is_watered_in_only_when_its_pack_says_so()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var lawn = await LawnAsync(api);
        var feed = await api.AddAsync(Chores, new { kind = "CHORE_KIND_FERTILISE", about = new { groundId = lawn }, when = Every(8), nextDue = Garden.Day(0), product = "Shed pellets", waterIn = true });
        await api.AddAsync(At(feed, ":finish"), new { amount = "Half a bag" });
        var record = Assert.Single((await api.ReadAsync(Records)).All("records"))!;
        Assert.Equal(("Shed pellets", "Half a bag", true), ((string)record["product"]!, (string)record["amount"]!, (bool)record["waterIn"]!));
        var water = Assert.Single(await JobsAsync(api, "WATER_IN"));
        Assert.StartsWith("Water it in: Fertilise Back lawn", (string)water["title"]!, StringComparison.Ordinal);
        await api.AddAsync($"{Jobs}/{(string)water["id"]!}:done", new { });
        Assert.Empty(await JobsAsync(api, "WATER_IN"));
        await api.AddAsync($"{Jobs}/{(string)water["id"]!}:undo", new { });
        Assert.Single(await JobsAsync(api, "WATER_IN"));

        var plain = await api.AddAsync(Chores, new { kind = "CHORE_KIND_FERTILISE", name = "Feed it", about = new { groundId = lawn }, when = Every(8), nextDue = Garden.Day(0) });
        await api.AddAsync(At(plain, ":finish"), new { });
        Assert.Single(await JobsAsync(api, "WATER_IN"));
    }

    [Fact]
    public async Task A_sprayed_lawn_finishes_its_chore_and_keeps_children_and_pets_off()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var lawn = await LawnAsync(api);
        var product = (string)(await api.AddAsync(Products, new { name = "Shed weeder", keepOffHours = 30, reapplyDays = 20 }))["id"]!;
        var spray = await api.AddAsync(Chores, new { kind = "CHORE_KIND_SPRAY", about = new { groundId = lawn }, when = Every(1), nextDue = Garden.Day(0), sprayProductId = product });
        // It's done by recording it, so its label's times are kept.
        Assert.Equal(["id"], await (await api.PostAsJsonAsync(At(spray, ":finish"), new { }, Ct)).RefusedAsync());
        // Nothing's picked from a lawn, so no days before picking are asked for.
        var said = await api.AddAsync(Sprays, new { spray = new { productId = product, groundIds = new[] { lawn } }, choreId = (string)spray["id"]! });
        Assert.Equal("Back lawn", (string)said["where"]!);
        Assert.StartsWith("Keep children and pets off Back lawn until ", (string)said["keepOff"]!, StringComparison.Ordinal);
        var now = await OneAsync(api, spray);
        // Weekly, but not before the label allows it again.
        Assert.Equal((Garden.Day(7), Garden.Day(21)), ((string)now["nextDue"]!, (string)now["offeredOn"]!));
        Assert.StartsWith("Its label allows it again from", (string)now["says"]!, StringComparison.Ordinal);

        // A child is told as well, on Home and among the jobs, and nobody takes the lawn away meanwhile.
        Assert.StartsWith("Keep children and pets off Back lawn", (string)Assert.Single((await child.ReadAsync(Jobs)).All("keepOff"))!, StringComparison.Ordinal);
        Assert.Contains((await child.ReadAsync("/v1/attention")).All("items"), i => ((string)i!["title"]!).StartsWith("Keep children and pets off Back lawn", StringComparison.Ordinal));
        Assert.NotEqual("", (string)(await child.ReadAsync(Grounds)).All("grounds").Single()!["keepOff"]!);
        Assert.Equal(["id"], await (await api.DeleteAsync($"{Grounds}/{lawn}", Ct)).RefusedAsync());

        // The record goes with the spray, and the chore is due as it was.
        var record = (string)(await api.ReadAsync(Records)).All("records").Single()!["id"]!;
        Assert.Equal(["id"], await (await api.DeleteAsync($"{Records}/{record}", Ct)).RefusedAsync());
        (await api.DeleteAsync($"{Sprays}/{(string)said["id"]!}", Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await api.ReadAsync(Records)).All("records"));
        Assert.Equal(Garden.Day(0), (string)(await OneAsync(api, spray))["nextDue"]!);
        Assert.Empty((await child.ReadAsync(Jobs)).All("keepOff"));

        // One whose label nobody has typed says to look at it.
        var other = (string)(await api.AddAsync(Products, new { name = "Old bottle" }))["id"]!;
        await api.AddAsync(Sprays, new { spray = new { productId = other, groundIds = new[] { lawn } } });
        Assert.Equal("Check the label for how long to keep children and pets off Back lawn.", (string)(await child.ReadAsync(Jobs)).All("keepOff").Single()!);
        // And there's nothing to wait for before picking.
        Assert.Empty((await api.ReadAsync(Sprays)).All("noPicking"));
    }

    /// <summary>Mowing a lawn that's to be kept off is said wherever the mowing is. It's never stopped, and one nobody has booked waits.</summary>
    [Fact]
    public async Task Mowing_a_sprayed_lawn_says_to_keep_off()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var lawn = await LawnAsync(api);
        // Both due today by how often, which nobody chose.
        var (mow, other) = (await MowAsync(api, lawn), await MowAsync(api, await LawnAsync(api, "Front lawn")));
        foreach (var one in new[] { mow, other }) await api.AddAsync(At(one, ":finish"), new { doneOn = Garden.Day(-14) });
        Assert.Equal("", (string)(await OneAsync(api, mow))["keepOff"]!);
        var product = (string)(await api.AddAsync(Products, new { name = "Shed weeder", keepOffHours = 30 }))["id"]!;
        await api.AddAsync(Sprays, new { spray = new { productId = product, groundIds = new[] { lawn } } });

        const string says = "It was sprayed: keep off until ";
        var now = await OneAsync(child, mow);
        Assert.StartsWith(says, (string)now["keepOff"]!, StringComparison.Ordinal);
        Assert.Equal(Garden.Day(0), (string)now["nextDue"]!);
        Assert.True(string.CompareOrdinal((string)now["offeredOn"]!, Garden.Day(1)) > 0);
        // Only the one that was sprayed.
        Assert.Equal((Garden.Day(0), ""), ((string)(await OneAsync(api, other))["offeredOn"]!, (string)(await OneAsync(api, other))["keepOff"]!));
        Assert.Equal("Mow Front lawn", (string)Assert.Single(await JobsAsync(api))["title"]!);

        // Booked, it stays on its day, and whoever looks at it there is told.
        (await api.PostAsJsonAsync(At(mow, ":book"), new { booking = new { on = Garden.Day(0), who = "Green Edges" } }, Ct)).EnsureSuccessStatusCode();
        now = await OneAsync(api, mow);
        Assert.Equal(Garden.Day(0), (string)now["offeredOn"]!);
        Assert.StartsWith(says, (string)now["keepOff"]!, StringComparison.Ordinal);
        Assert.Contains(says, (string)(await JobsAsync(api)).Single(j => (string)j["title"]! == "Mow Back lawn")["detail"]!, StringComparison.Ordinal);
        Assert.Contains((await api.ReadAsync($"/v1/calendar?first_day={Garden.Day(0)}&last_day={Garden.Day(3)}")).All("entries"), e => ((string)e!["detail"]!).Contains(says, StringComparison.Ordinal));
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        // And it can be done all the same.
        await api.AddAsync(At(mow, ":finish"), new { });
        Assert.Equal(Garden.Day(0), (string)(await OneAsync(api, mow))["lastDone"]!);
    }

    [Fact]
    public async Task With_spraying_off_its_chores_arent_there_and_the_warning_still_is()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var lawn = await LawnAsync(api);
        var product = (string)(await api.AddAsync(Products, new { name = "Shed weeder", keepOffHours = 30 }))["id"]!;
        await api.AddAsync(Chores, new { kind = "CHORE_KIND_SPRAY", about = new { groundId = lawn }, when = Every(1), nextDue = Garden.Day(0) });
        await api.AddAsync(Sprays, new { spray = new { productId = product, groundIds = new[] { lawn } } });
        Assert.Single(await JobsAsync(api));
        (await api.PutAsJsonAsync("/v1/settings/potager.spraying", new { level = "SETTING_LEVEL_HOUSEHOLD", value = "false" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Empty(await JobsAsync(api));
        Assert.Empty((await api.ReadAsync(Chores)).All("chores"));
        Assert.Single((await api.ReadAsync(Jobs)).All("keepOff"));
    }

    [Fact]
    public async Task People_are_told_the_day_before_and_on_the_day_by_choice()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync(Jobs);
        var time = DateTime.UtcNow.AddHours(10).AddMinutes(-1).ToString("HH:mm", CultureInfo.InvariantCulture);
        object Kind(string kind, int before, bool on = true) => new { kind = "potager." + kind, enabled = on, lead = new { daysBefore = before, time } };
        (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { Kind("chore", 0), Kind("chore_before", 1) } }, Ct)).EnsureSuccessStatusCode();
        (await child.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { Kind("chore", 0), Kind("chore_before", 1, false) } }, Ct)).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        var lawn = await LawnAsync(api);
        var me = (string)(await api.ReadAsync("/potager/v1/chore-people")).All("people").Single(p => (bool?)p!["isMe"] == true)!["id"]!;
        // Tomorrow's. Off is off the phone: it's under the bell for both (ADR 0018).
        await MowAsync(api, lawn, Garden.Day(1));
        Assert.Equal((2, 0), (await TellAsync(foyer), await TellAsync(foyer)));
        // Today's, for both; and one that's the parent's own.
        var today = await api.AddAsync(Chores, new { kind = "CHORE_KIND_EDGE", about = new { groundId = lawn }, when = Every(2), nextDue = Garden.Day(0) });
        Assert.Equal((2, 0), (await TellAsync(foyer), await TellAsync(foyer)));
        await api.AddAsync(Chores, new { kind = "CHORE_KIND_TRIM", when = Every(2), nextDue = Garden.Day(0), personId = me });
        Assert.Equal(1, await TellAsync(foyer));
        // Done, it's off their lists.
        Assert.Contains("Edge Back lawn", await ToldAsync(child), StringComparison.Ordinal);
        await api.AddAsync(At(today, ":finish"), new { });
        Assert.DoesNotContain("Edge Back lawn", await ToldAsync(child), StringComparison.Ordinal);

        static async Task<string> ToldAsync(HttpClient who) => (await who.ReadAsync("/v1/attention")).ToString();
    }

    [Fact]
    public async Task Search_attention_and_the_calendar_have_them()
    {
        await using var foyer = await Garden.StartAsync(services, true, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var lawn = await LawnAsync(api);
        var mow = await MowAsync(api, lawn, Garden.Day(2));
        var hits = (await api.AddAsync("/v1/search", new { q = "back lawn" })).All("hits").Select(h => (string)h!["title"]!).ToList();
        Assert.Contains("Back lawn", hits);
        Assert.Contains("Mow Back lawn", hits);
        Assert.Contains((await api.ReadAsync($"/v1/calendar?first_day={Garden.Day(0)}&last_day={Garden.Day(10)}")).All("entries"), e => ((string)e!["title"]!, (string)e["firstDay"]!) == ("Mow Back lawn", Garden.Day(2)));
        Assert.DoesNotContain((await api.ReadAsync("/v1/attention")).All("items"), i => ((string)i!["title"]!).Contains("Mow", StringComparison.Ordinal));
        _ = mow;
    }

    /// <summary>With the house's jobs and bins, in the one list: booked, late and due, and when the green bin takes what's cut.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Theyre_around_the_house_with_when_the_garden_waste_goes(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["potager", "tablinum"], () => [new PotagerModule(), new Tablinum.TablinumModule()], Arrangement.NoRounds);
        using var api = await foyer.ApiAsync("parent");
        var lawn = await LawnAsync(api);
        var hedge = await LawnAsync(api, "Front hedge", "HEDGE");
        // Known once they have used Foyer.
        await api.ReadAsync("/v1/assistants");
        var me = (string)(await api.ReadAsync("/potager/v1/chore-people")).All("people").Single(p => (bool?)p!["isMe"] == true)!["id"]!;
        await api.AddAsync("/tablinum/v1/bins", new { name = "Green", lid = "#27b981", count = 1, holds = "", gardenWaste = true, schedule = new { every = new { weeks = 2, known = Garden.Day(4), day = "BIN_WEEKDAY_" + Garden.Today.AddDays(4).DayOfWeek.ToString().ToUpperInvariant() } } });
        var mow = await MowAsync(api, lawn, Garden.Day(1));
        (await api.PostAsJsonAsync(At(mow, ":book"), new { booking = new { on = Garden.Day(1), from = "09:00", to = "11:00", who = "Green Edges" } }, Ct)).EnsureSuccessStatusCode();
        await api.AddAsync(Chores, new { kind = "CHORE_KIND_TRIM", about = new { groundId = hedge }, when = Every(20), nextDue = Garden.Day(2), personId = me, makesWaste = true });
        var weed = await api.AddAsync(Chores, new { kind = "CHORE_KIND_WEED", when = Every(1) });
        await api.AddAsync(At(weed, ":finish"), new { doneOn = Garden.Day(-12) });

        var all = (await api.ReadAsync("/v1/around")).All("entries").Where(e => (string)e!["part"]! == "potager").Select(e => e!).ToList();
        Assert.Equal(["Weed the garden", "Mow Back lawn, booked", "Trim Front hedge"], all.Select(e => (string)e["title"]!));
        Assert.Equal([true, false, false], all.Select(e => (bool?)e["late"] == true));
        Assert.Equal((true, "09:00", "11:00"), ((bool)all[1]["booked"]!, (string)all[1]["start"]!, (string)all[1]["end"]!));
        Assert.Equal((Garden.Day(2), Garden.Day(4), true), ((string)all[2]["day"]!, (string)all[2]["gardenWasteOn"]!, (bool)all[2]["isMine"]!));
        Assert.Equal("", (string)all[1]["gardenWasteOn"]!);
        Assert.Equal("Trim Front hedge", (string)Assert.Single((await api.ReadAsync("/v1/around?mine=true")).All("entries"), e => (string)e!["part"]! == "potager")!["title"]!);

        // Off one person's calendar with the rest of the garden, they're still around the house.
        async Task<int> OnCalendarAsync() => (await api.ReadAsync($"/v1/calendar?first_day={Garden.Day(0)}&last_day={Garden.Day(10)}")).All("entries").Count(e => (string)e!["part"]! == "potager");
        Assert.NotEqual(0, await OnCalendarAsync());
        (await api.PutAsJsonAsync("/v1/people/me/settings/potager.on_calendar", new { value = "false" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(0, await OnCalendarAsync());
        Assert.Equal(all.Count, (await api.ReadAsync("/v1/around")).All("entries").Count(e => (string)e!["part"]! == "potager"));
    }
}
