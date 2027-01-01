using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;

namespace Tablinum.IntegrationTests;

/// <summary>Jobs that aren't for a thing, done once or booked, and things that are in several rooms.</summary>
public class HouseJobsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];
    private static readonly object Once = new { once = new { } }, WhenNeeded = new { whenNeeded = new { } }, Yearly = new { every = new { count = 12, unit = "UNIT_MONTHS" } };

    private static async Task<string[]> CalendarAsync(HttpClient who) => [.. (await who.GetFromJsonAsync<JsonNode>($"/v1/calendar?first_day={House.In(0)}&last_day={House.In(40)}", Ct))!["entries"]!.AsArray()
        .Where(e => (string)e!["part"]! == "tablinum").Select(e => $"{e!["firstDay"]} {e["title"]}|{e["detail"]}|{(e["startTime"] is null ? "" : "timed")}{(e["endTime"] is null ? "" : " until")}")];

    private static async Task<string> SearchAsync(HttpClient browser, string words) => await (await browser.SendFormAsync("/search", "/search", ("_handler", "search"), ("q", words))).Content.ReadAsStringAsync(Ct);

    [Theory, MemberData(nameof(Both))]
    public async Task Pest_control_is_booked_moved_and_done(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var alex = await foyer.SignInAsync("alex");
        await child.MeAsync();
        var job = await adult.PostItAsync("jobs", new { name = "Pest control", schedule = Yearly, nextDue = House.In(2), booking = new { on = House.In(9), from = "09:00", until = "11:00", tradeName = "Ant & Co", tradePhone = "07 5550 0199", note = "Clear the kitchen benches", costCents = 18000 } });
        var trade = Assert.Single((await adult.GetItAsync("trades")).All("trades"));
        Assert.Equal(("", "", "Ant & Co", "07 5550 0199"), (job.Say("thingId"), job.Say("place"), trade.Say("name"), trade.Say("phone")));

        // On the day it's booked, with its times, and not on the day it was due.
        Assert.Equal([$"{House.In(9)} Pest control, booked|Ant & Co, The whole house|timed until"], await CalendarAsync(child));
        Assert.Empty((await adult.GetItAsync($"jobs?dueFrom={House.In(0)}&dueTo={House.In(8)}")).All("jobs"));
        // What it's expected to cost is for those who see costs.
        Assert.Equal(("0", "18000"), ((await child.GetItAsync($"jobs/{job.Id()}")).GetProperty("booking").Say("costCents"), (await adult.GetItAsync($"jobs/{job.Id()}")).GetProperty("booking").Say("costCents")));
        await child.PostItAsync($"jobs/{job.Id()}:book", new { booking = new { on = House.In(10) } }, 403);
        await child.PostItAsync($"jobs/{job.Id()}:cancelBooking", new { }, 403);

        // The same people by name aren't added twice. An old page moves nothing.
        var moved = await adult.PostItAsync($"jobs/{job.Id()}:book", new { revision = job.Say("revision"), booking = new { on = House.In(12), tradeName = "ant & co" } });
        Assert.Single((await adult.GetItAsync("trades")).All("trades"));
        Assert.NotEmpty((await adult.PostItAsync($"jobs/{job.Id()}:book", new { revision = job.Say("revision"), booking = new { on = House.In(13) } }, 400)).Wrong("revision"));
        // Changing the rest of it leaves the booking alone.
        var edited = await adult.PutItAsync($"jobs/{job.Id()}", new { name = "Pest control", schedule = Yearly, place = "Outside", nextDue = House.In(2), revision = moved.Say("revision") });
        Assert.Equal((House.In(12), "Outside"), (edited.GetProperty("booking").Say("on"), edited.Say("place")));
        Assert.Equal([$"{House.In(12)} Pest control, booked|Ant & Co, Outside|"], await CalendarAsync(child));
        Assert.Contains("Ant &amp; Co, <a", await alex.GetStringAsync($"/tablinum/upkeep/{job.Id()}", Ct));
        // Cancelled, it's due when it was.
        for (var i = 0; i < 2; i++) await adult.PostItAsync($"jobs/{job.Id()}:cancelBooking", new { });
        Assert.Equal([$"{House.In(2)} Pest control|Due, Outside|"], await CalendarAsync(child));

        foreach (var (field, booking) in new (string, object)[]
        {
            ("booking.on", new { }), ("booking.on", new { on = House.In(-1) }), ("booking.from", new { on = House.In(1), until = "09:00" }), ("booking.until", new { on = House.In(1), from = "10:00", until = "09:00" }),
            ("booking.from", new { on = House.In(1), from = "9am" }), ("booking.tradeId", new { on = House.In(1), tradeId = Guid.NewGuid() }), ("booking.tradeName", new { on = House.In(1), tradePhone = "07 5550 0111" }), ("booking.tradePhone", new { on = House.In(1), tradeName = "X", tradePhone = "ring me" }),
        }) Assert.NotEmpty((await adult.PostItAsync($"jobs/{job.Id()}:book", new { booking }, 400)).Wrong(field));

        // Done by whoever came, with its certificate. The next is counted by its schedule, and the booking is over.
        var now = await adult.PostItAsync($"jobs/{job.Id()}:book", new { booking = new { on = House.In(0), tradeId = trade.Id() } });
        var done = await adult.PostItAsync($"jobs/{job.Id()}:finish", new { round = now.Say("round"), tradeId = trade.Id(), costCents = 17500 });
        Assert.Equal((House.Iso(House.Today.AddMonths(12)), false, "Outside"), (done.GetProperty("job").Say("nextDue"), done.GetProperty("job").TryGetProperty("booking", out var left) && left.ValueKind != System.Text.Json.JsonValueKind.Null, done.GetProperty("work").Say("place")));
        var work = done.GetProperty("work").Id();
        var paper = await adult.PostItAsync($"work/{work}/papers", new { kind = "PAPER_KIND_OTHER", name = "Certificate", content = House.Pdf });
        Assert.Equal((work, job.Id(), ""), (paper.Say("workId"), paper.Say("jobId"), paper.Say("thingId")));
        Assert.Contains("Certificate", await alex.GetStringAsync("/tablinum/papers", Ct));
        Assert.Contains("Certificate", await alex.GetStringAsync($"/tablinum/upkeep/{job.Id()}", Ct));
        Assert.Contains($"/tablinum/upkeep/{job.Id()}", await SearchAsync(alex, "certif"));
        Assert.Contains("Pest control", await alex.GetStringAsync("/tablinum/upkeep/done", Ct));
        Assert.Contains("Pest control", await alex.GetStringAsync($"/tablinum/trades/{trade.Id()}", Ct));
        // Taken back, they're still to come, and the paper stays.
        await adult.DeleteItAsync($"work/{work}");
        Assert.Equal(House.In(0), (await adult.GetItAsync($"jobs/{job.Id()}")).GetProperty("booking").Say("on"));
        Assert.Single((await adult.GetItAsync("papers")).All("papers"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Once_is_over_when_its_done_and_can_be_read(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        Assert.NotEmpty((await adult.PostItAsync("jobs", new { name = "Move the couch", schedule = Once }, 400)).Wrong("nextDue"));
        var job = await adult.PostItAsync("jobs", new { name = "Move the couch", place = "Hallway", schedule = Once, nextDue = House.In(0) });
        Assert.Contains("Hallway", await alex.GetStringAsync("/", Ct));
        var done = await adult.PostItAsync($"jobs/{job.Id()}:finish", new { round = "0" });
        Assert.Equal(("True", ""), (done.GetProperty("job").Say("isOver"), done.GetProperty("job").Say("nextDue")));
        // An older caller isn't given a job with no day.
        Assert.Empty((await adult.GetItAsync("jobs")).All("jobs"));
        Assert.Single((await adult.GetItAsync("jobs?all=true")).All("jobs"));
        Assert.NotEmpty((await adult.PostItAsync($"jobs/{job.Id()}:finish", new { round = done.GetProperty("job").Say("round") }, 400)).Wrong("round"));
        Assert.NotEmpty((await adult.PostItAsync($"jobs/{job.Id()}:book", new { booking = new { on = House.In(3) } }, 400)).Wrong("booking.on"));
        var page = await alex.GetStringAsync($"/tablinum/upkeep/{job.Id()}", Ct);
        Assert.Contains("Move the couch", page);
        Assert.DoesNotContain($"/tablinum/upkeep/{job.Id()}/done", page);
        Assert.Contains($"/tablinum/upkeep/{job.Id()}", await SearchAsync(alex, "couch"));
        await adult.DeleteItAsync($"work/{done.GetProperty("work").Id()}");
        Assert.Equal(House.In(0), Assert.Single((await adult.GetItAsync("jobs")).All("jobs")).Say("nextDue"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_round_goes_from_room_to_room(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await adult.MeAsync();
        await child.MeAsync();
        var (alarms, sensors) = (await adult.ThingAsync("Smoke alarms"), await adult.ThingAsync("Sensors"));
        var rooms = (await adult.PostItAsync($"things/{alarms}/rooms", new { names = new[] { "Hallway", "Study", "hallway" }, batteryName = "9V battery", batteryCount = 1 })).All("rooms");
        // Sent twice, they're there once.
        Assert.Equal(2, (await adult.PostItAsync($"things/{alarms}/rooms", new { names = new[] { "Hallway", "Study" } })).All("rooms").Length);
        await adult.PostItAsync($"things/{sensors}/rooms", new { names = new[] { "Laundry" } });
        await child.PostItAsync($"things/{sensors}/rooms", new { names = new[] { "Mine" } }, 403);
        var battery = Assert.Single((await adult.GetItAsync("consumables")).All("consumables")).Id();
        await adult.PostItAsync($"consumables/{battery}:count", new { left = 3 });
        async Task<string> LeftAsync() => (await adult.GetItAsync("consumables")).All("consumables")[0].Say("left");

        var job = await adult.PostItAsync("jobs", new { thingId = alarms, name = "Smoke alarms and sensors", schedule = Yearly, nextDue = House.In(0), also = new { things = new[] { new { thingId = sensors } } } });
        Assert.Equal(["Hallway", "Study", "Laundry"], job.All("rooms").Select(r => r.Say("roomName")));
        var (hall, study, laundry) = (rooms[0].Id(), rooms[1].Id(), job.All("rooms")[2].Say("roomId"));
        Task<System.Text.Json.JsonElement> Say(HttpClient who, string room, string result, string note = "", int status = 200, string round = "0") => who.PostItAsync($"jobs/{job.Id()}:checkRoom", new { round, roomId = room, result = "ROOM_RESULT_" + result, note }, status);

        // Two people at once: each is kept.
        await Task.WhenAll(Say(adult, hall, "BATTERY_CHANGED"), Say(child, study, "FINE"));
        Assert.Equal(["ROOM_RESULT_BATTERY_CHANGED", "ROOM_RESULT_FINE", "ROOM_RESULT_UNSPECIFIED"], (await adult.GetItAsync($"jobs/{job.Id()}")).All("rooms").Select(r => r.Say("result")));
        Assert.Equal("2", await LeftAsync());
        // Said again, nothing more is used; taken back, it's put back.
        await Say(adult, hall, "BATTERY_CHANGED");
        Assert.Equal("2", await LeftAsync());
        await Say(adult, hall, "UNSPECIFIED");
        Assert.Equal("3", await LeftAsync());
        Assert.Empty((await adult.GetItAsync($"battery-changes?roomId={hall}")).All("changes"));
        Assert.NotEmpty((await Say(adult, hall, "NEEDS_SOMETHING", status: 400)).Wrong("note"));
        await Say(child, hall, "NEEDS_SOMETHING", "New bracket");
        var made = (await adult.GetItAsync("jobs")).All("jobs").Single(j => j.Say("name") == "New bracket");
        Assert.Equal(("Hallway", House.In(0), "Smoke alarms"), (made.Say("place"), made.Say("nextDue"), made.Say("thingName")));
        Assert.Empty(made.All("rooms"));
        await Say(child, hall, "UNSPECIFIED");
        await adult.GetItAsync($"jobs/{made.Id()}", 404);

        // Finished with one left, which is said.
        await Say(child, hall, "FINE");
        var done = await child.PostItAsync($"jobs/{job.Id()}:finish", new { round = "0" });
        Assert.Equal(("2", "Laundry (Sensors)"), (done.GetProperty("work").Say("roomsChecked"), done.GetProperty("work").All("roomsLeft").Single().ToString()));
        Assert.All(done.GetProperty("job").All("rooms"), r => Assert.Equal("ROOM_RESULT_UNSPECIFIED", r.Say("result")));
        // A tick from a page of the round before changes nothing.
        Assert.NotEmpty((await Say(child, hall, "FINE", status: 400)).Wrong("round"));
        // Undone, it's where it was; and the last room finishes it.
        await child.DeleteItAsync($"work/{done.GetProperty("work").Id()}");
        job = await adult.GetItAsync($"jobs/{job.Id()}");
        Assert.Equal(["ROOM_RESULT_FINE", "ROOM_RESULT_FINE", "ROOM_RESULT_UNSPECIFIED"], job.All("rooms").Select(r => r.Say("result")));
        var last = await Say(child, laundry, "FINE", round: job.Say("round"));
        Assert.Equal(("3", House.Iso(House.Today.AddMonths(12))), (last.GetProperty("work").Say("roomsChecked"), last.GetProperty("job").Say("nextDue")));
        Assert.Empty(last.GetProperty("work").All("roomsLeft"));

        // The thing it was for goes, and the round goes on with the other.
        await adult.DeleteItAsync($"things/{alarms}");
        job = await adult.GetItAsync($"jobs/{job.Id()}");
        Assert.Equal((sensors, "Laundry"), (job.Say("thingId"), Assert.Single(job.All("rooms")).Say("roomName")));
        Assert.NotEmpty((await adult.GetItAsync($"work?jobId={job.Id()}")).All("work"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_low_battery_makes_one_job_and_its_history(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var robin = await foyer.SignInAsync("child-robin");
        await adult.MeAsync();
        var me = await child.MeAsync();
        var (_, childs) = (await FoyerTests.SignUpAsync(adult), await FoyerTests.SignUpAsync(child));
        var sensors = await adult.ThingAsync("Sensors");
        var room = (await adult.PostItAsync($"things/{sensors}/rooms", new { names = new[] { "Study", "Laundry" }, batteryName = "AAA battery", batteryCount = 2 })).All("rooms")[0];
        var battery = room.Say("batteryId");
        await adult.PostItAsync($"consumables/{battery}:count", new { left = 2 });
        // Never due and never in the calendar, whatever was changed when.
        await adult.PutItAsync($"rooms/{room.Id()}", new { name = "Study", batteryId = battery, batteryCount = 2, batteryChanged = House.In(-240), revision = room.Say("revision") });
        await adult.PostItAsync("jobs", new { thingId = sensors, name = "Wipe them", schedule = WhenNeeded });
        Assert.Empty(await CalendarAsync(adult));
        Assert.Empty((await adult.GetItAsync("overview")).All("due"));
        Assert.Contains("/tablinum/low", await robin.GetStringAsync("/", Ct));
        Assert.Contains($"/tablinum/low#r-{room.Id()}", await SearchAsync(robin, "low battery study"));

        // Pressed by two people, it's one job.
        var both = await Task.WhenAll(child.PostItAsync($"rooms/{room.Id()}:lowBattery", new { personId = me }), adult.PostItAsync($"rooms/{room.Id()}:lowBattery", new { personId = me }));
        var job = both[0].GetProperty("job");
        Assert.Equal(job.Id(), both[1].GetProperty("job").Id());
        Assert.Equal(("Change the battery", "Study", House.In(0), "True"), (job.Say("name"), job.Say("place"), job.Say("nextDue"), job.Say("isBatteryChange")));
        // Whose job it is hears, once, and it isn't said to be due as well.
        Assert.Equal(1, await FoyerTests.RoundAsync(foyer, DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.Equal(0, await FoyerTests.RoundAsync(foyer, DateTimeOffset.UtcNow.AddMinutes(2)));
        Assert.Equal((childs, "Low battery: Study"), foyer.Pushes.Sent.Select(s => (s.Endpoint, s.Notice.Title)).Single());

        var done = await child.PostItAsync($"jobs/{job.Id()}:finish", new { round = job.Say("round") });
        var change = (await adult.GetItAsync($"battery-changes?thingId={sensors}")).All("changes");
        Assert.Equal([(House.In(0), "240"), (House.In(-240), "0")], change.Select(c => (c.Say("on"), c.Say("lastedDays"))));
        // None left, so there's a next one to buy for, on no day.
        var buy = Assert.Single((await adult.GetItAsync("overview")).All("toBuy"));
        Assert.Equal(("2", "", "The next battery that runs low"), (buy.Say("shortBy"), buy.Say("neededBy"), buy.Say("neededFor")));
        Assert.Equal("", (await adult.GetItAsync("rooms")).All("rooms").Single(r => r.Id() == room.Id()).Say("lowJobId"));
        // Taken back, all of it is.
        await child.DeleteItAsync($"work/{done.GetProperty("work").Id()}");
        Assert.Single((await adult.GetItAsync($"battery-changes?thingId={sensors}")).All("changes"));
        Assert.Equal(("2", job.Id()), ((await adult.GetItAsync("consumables")).All("consumables")[0].Say("left"), (await adult.GetItAsync("rooms")).All("rooms").Single(r => r.Id() == room.Id()).Say("lowJobId")));
        // The room goes, and so does changing its battery.
        await adult.DeleteItAsync($"rooms/{room.Id()}");
        await adult.GetItAsync($"jobs/{job.Id()}", 404);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_visit_is_told_the_day_before_and_isnt_told_as_due(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        await adult.MeAsync();
        await FoyerTests.SignUpAsync(adult);
        var job = await adult.PostItAsync("jobs", new { name = "Pest control", schedule = Yearly, nextDue = House.In(3), booking = new { on = House.In(6), from = "09:00", until = "11:00", tradeName = "Ant & Co", note = "Clear the benches" } });
        DateTimeOffset FiveOn(int days) => new DateTimeOffset(House.Today.AddDays(days).ToDateTime(new TimeOnly(17, 0)), TimeSpan.FromHours(10)).ToUniversalTime();
        Assert.Equal(0, await FoyerTests.RoundAsync(foyer, FiveOn(2)));
        Assert.Equal(1, await FoyerTests.RoundAsync(foyer, FiveOn(5)));
        Assert.Equal(0, await FoyerTests.RoundAsync(foyer, FiveOn(5).AddMinutes(1)));
        var said = foyer.Pushes.Sent.Single().Notice;
        Assert.Equal(("Pest control: tomorrow, 9 am to 11 am", "The whole house. Ant & Co. Clear the benches."), (said.Title, said.Body));
        // Another time the same day is news.
        await adult.PostItAsync($"jobs/{job.Id()}:book", new { booking = new { on = House.In(6), from = "13:00" } });
        Assert.Equal(1, await FoyerTests.RoundAsync(foyer, FiveOn(5).AddMinutes(2)));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Forms_without_javascript(bool split)
    {
        await using var foyer = await House.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        // From a day in the calendar, for the whole house, once.
        Assert.Contains($"/tablinum/upkeep/new?on={House.In(1)}", await alex.GetStringAsync($"/calendar?view=month&day={House.In(1)}", Ct));
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.DoesNotContain("/tablinum/upkeep/new?on", await robin.GetStringAsync("/calendar?view=month", Ct));
        var form = await alex.FormAsync($"/tablinum/upkeep/new?on={House.In(4)}&start=pests", f => f.QuerySelector("[name='Form.Name']") is not null);
        Assert.Equal(("Pest control", "", House.In(4)), (form["Form.Name"], form["Form.Thing"], form["Form.NextDue"]));
        form["Form.Booking.On"] = House.In(4);
        form["Form.Booking.Name"] = "Ant & Co";
        var saved = await form.PostAsync();
        saved.Is(HttpStatusCode.Redirect);
        var job = Assert.Single((await adult.GetItAsync("jobs")).All("jobs"));
        Assert.Equal(("Ant & Co", true), (job.GetProperty("booking").Say("tradeName"), job.GetProperty("schedule").TryGetProperty("once", out _)));

        // Finished with its certificate; a file that isn't one finishes nothing.
        var page = $"/tablinum/upkeep/{job.Id()}";
        static bool Finishes(AngleSharp.Html.Dom.IHtmlFormElement f) => f.QuerySelector("[name='Finish.Round']") is not null;
        var finish = await alex.FormAsync(page, Finishes);
        finish["Paper.Name"] = "Certificate";
        Assert.Contains("Choose a PDF", await (await finish.PostAsync(("file", "<b>no</b>"u8.ToArray()))).Content.ReadAsStringAsync(Ct));
        Assert.Empty((await adult.GetItAsync("work")).All("work"));
        (await finish.PostAsync(("file", House.Pdf))).Is(HttpStatusCode.Redirect);
        Assert.Equal("Certificate", Assert.Single((await adult.GetItAsync("papers")).All("papers")).Say("name"));

        // A tick sent later by a phone is for the day it was pressed, and says so when it was too late.
        var thing = await adult.ThingAsync("Smoke alarms");
        var room = (await adult.PostItAsync($"things/{thing}/rooms", new { names = new[] { "Hallway" } })).All("rooms")[0].Id();
        var round = await adult.JobAsync(thing, "Test them");
        for (var i = 0; i < 2; i++)
        {
            using var sent = new HttpRequestMessage(HttpMethod.Post, $"/tablinum/upkeep/{round.Id()}/rooms/{room}") { Content = new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(robin)), new("round", "0"), new("result", "fine")]) };
            sent.Headers.Add("X-Foyer-Change", Guid.NewGuid().ToString());
            sent.Headers.Add("X-Foyer-Made", DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var answer = await robin.SendAsync(sent, Ct);
            Assert.Equal(i == 1, answer.Headers.Location!.OriginalString.Contains("error=", StringComparison.Ordinal));
        }

        Assert.Equal(House.In(-2), (await adult.GetItAsync($"jobs/{round.Id()}")).Say("lastDone"));
        var kept = await robin.GetFromJsonAsync<JsonNode>("/tablinum/offline/data", Ct);
        Assert.Equal([$"/tablinum/upkeep/{round.Id()}"], kept!["saves"]!.AsArray().Select(s => (string)s!["url"]!));
    }

    private static async Task<string> TokenAsync(HttpClient who) => System.Text.RegularExpressions.Regex.Match(await who.GetStringAsync("/tablinum/upkeep", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
}
