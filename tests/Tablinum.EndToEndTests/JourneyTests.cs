using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

[assembly: AssemblyFixture(typeof(Services))]
[assembly: AssemblyFixture(typeof(Tablinum.EndToEndTests.Browser))]

namespace Tablinum.EndToEndTests;

public sealed class Browser : IAsyncLifetime
{
    private readonly BrowserServer server = new();
    private IPlaywright playwright = null!;
    public IBrowser Chromium { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await server.StartAsync();
        playwright = await Playwright.CreateAsync();
        Chromium = await server.ConnectAsync(playwright.Chromium);
    }

    public async ValueTask DisposeAsync()
    {
        playwright?.Dispose();
        await server.DisposeAsync();
    }
}

/// <summary>From an empty house to a job done, as a person would, with and without JavaScript.</summary>
public class JourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Manual = "%PDF-1.4 a made-up manual"u8.ToArray();
    private static string In(int days) => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<IPage> SignInAsync(Arrangement foyer, string username, BrowserNewContextOptions? options = null)
    {
        var context = await browser.Chromium.NewContextAsync(options);
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(username);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return page;
    }

    private static ILocator Press(ILocator within, string name) => within.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task From_an_empty_house_to_a_job_done(bool split, bool javascript)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["tablinum"], () => [new TablinumModule()], null);
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = javascript, ViewportSize = new() { Width = 390, Height = 844 }, HasTouch = true });
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        var main = page.Locator("#app");

        await page.GotoAsync(new Uri(foyer.Address, "tablinum/things").ToString());
        await page.GetByRole(AriaRole.Link, new() { Name = "Add" }).First.ClickAsync();
        await Expect(page.GetByLabel("Name", new() { Exact = true })).ToBeVisibleAsync();
        // Nothing filled in: it says so where it's wrong, and keeps the rest.
        await page.GetByLabel("Make", new() { Exact = true }).FillAsync("Brightwash");
        await Press(main, "Save").ClickAsync();
        await Expect(page.Locator("#form-name-error")).Not.ToBeEmptyAsync();
        await Expect(page.GetByLabel("Make", new() { Exact = true })).ToHaveValueAsync("Brightwash");
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Dishwasher");
        await page.GetByLabel("Room or place").FillAsync("Kitchen");
        await Press(main, "Save").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Dishwasher");

        // Its manual, after a file that isn't one.
        await page.GetByText("Add a paper").ClickAsync();
        await page.GetByLabel("File").SetInputFilesAsync(new FilePayload { Name = "manual.pdf", MimeType = "application/pdf", Buffer = "<script>alert(1)</script>"u8.ToArray() });
        await Press(page.Locator("#papers"), "Add").ClickAsync();
        await Expect(page.Locator("#paper-error")).ToContainTextAsync("Choose a PDF");
        await page.GetByLabel("File").SetInputFilesAsync(new FilePayload { Name = "manual.pdf", MimeType = "application/pdf", Buffer = Manual });
        await Press(page.Locator("#papers"), "Add").ClickAsync();
        await Expect(page.Locator("#papers a", new() { HasText = "Manual" })).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Add a job" }).ClickAsync();
        await page.GetByLabel("Job", new() { Exact = true }).FillAsync("Clean the filter");
        await Expect(page.GetByLabel("What it's for")).Not.ToHaveValueAsync("");
        await page.GetByLabel("Next due").FillAsync(In(0));
        await page.GetByLabel("Steps, one on each line").FillAsync("Lift out the lower rack.\nRinse the filter.");
        await Press(main, "Save").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Clean the filter");
        await Expect(main).ToContainTextAsync("Rinse the filter.");

        await page.GetByText("Add something it uses").ClickAsync();
        await page.GetByLabel("What", new() { Exact = true }).FillAsync("Fine filter");
        await page.GetByLabel("How many you have").FillAsync("1");
        await Press(page.Locator("#uses"), "Add").ClickAsync();
        await Expect(page.Locator("#uses")).ToContainTextAsync("1 left");

        await page.GotoAsync(new Uri(foyer.Address, "tablinum/upkeep").ToString());
        await Press(main, "Done").ClickAsync();
        await Expect(page.Locator(".said-done")).ToContainTextAsync("Clean the filter: done");
        await Expect(main).ToContainTextAsync("Nothing due");
        await Expect(main).ToContainTextAsync("1 × Fine filter");
        await Press(main, "Undo").ClickAsync();
        await Expect(Press(main, "Done")).ToBeVisibleAsync();

        // Said properly, with a cost.
        await main.GetByRole(AriaRole.Link, new() { Name = "Clean the filter" }).ClickAsync();
        await page.GetByText("Done another day").ClickAsync();
        await page.GetByLabel("When").FillAsync(In(-2));
        await page.GetByLabel("Cost, if any").FillAsync("12.50");
        await page.GetByLabel("Note").FillAsync("It was filthy");
        await Press(main, "Save as done").ClickAsync();
        await Expect(page.Locator(".said-done")).ToContainTextAsync("Next due");
        await page.GotoAsync(new Uri(foyer.Address, "tablinum/things").ToString());
        await main.GetByRole(AriaRole.Link, new() { Name = "Dishwasher" }).First.ClickAsync();
        await Expect(main).ToContainTextAsync("It was filthy");
        await Expect(main).ToContainTextAsync("$12.50");

        // Bought, counted, and gone from the list.
        await page.GotoAsync(new Uri(foyer.Address, "tablinum/consumables").ToString());
        await main.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Bought") }).ClickAsync();
        await Expect(main).ToContainTextAsync("Enough of everything");
        Assert.Empty(problems);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task From_no_bins_to_bins_that_are_out(bool javascript)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["tablinum"], () => [new TablinumModule()], null);
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = javascript, ViewportSize = new() { Width = 390, Height = 844 }, HasTouch = true });
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        var main = page.Locator("#app");
        await page.GotoAsync(new Uri(foyer.Address, "tablinum/upkeep").ToString());
        await main.Locator("a[href='/tablinum/bins/setup']").First.ClickAsync();

        // Red and yellow went out six days ago, and it's every week on tomorrow's day.
        await main.GetByText("It went out last time").Nth(1).ClickAsync();
        await main.GetByLabel("When was last time?").FillAsync(In(-6));
        await main.GetByLabel("Collected on").SelectOptionAsync(DateOnly.ParseExact(In(1), "yyyy-MM-dd", null).DayOfWeek.ToString());
        await Press(main, "See the next six weeks").ClickAsync();
        await Expect(main).ToContainTextAsync("Look these over");
        await Press(main, "That's right, save").ClickAsync();
        // A week after red and yellow it's red and green, and that's tomorrow.
        await Expect(page.Locator("#next h2")).ToHaveTextAsync("Red and green");

        // One press for everybody, and it can be taken back.
        await Press(main, "Bins are out").ClickAsync();
        await Expect(page.Locator("#next")).ToContainTextAsync("They're out");
        await Press(main, "They aren't out").ClickAsync();
        await Expect(Press(main, "Bins are out")).ToBeVisibleAsync();

        // Another lid, of no usual colour: picked from the picker or typed.
        await page.GotoAsync(new Uri(foyer.Address, "tablinum/bins/new").ToString());
        await main.GetByLabel("Name", new() { Exact = true }).FillAsync("Purple");
        // The days are there once that way is the one chosen.
        await Expect(main.GetByLabel("Monday", new() { Exact = true })).ToBeHiddenAsync();
        await main.GetByLabel("On these days, every week").CheckAsync();
        await main.GetByLabel("Monday", new() { Exact = true }).CheckAsync();
        await Expect(main.GetByLabel("Days, one on each line")).ToBeHiddenAsync();
        if (javascript)
        {
            await main.GetByLabel("Pick it").First.EvaluateAsync("i => { i.value = '#7a3fa0'; i.dispatchEvent(new Event('input', { bubbles: true })); }");
            await Expect(main.GetByLabel("Another colour for the lid")).ToHaveValueAsync("#7a3fa0");
        }
        else await main.GetByLabel("Another colour for the lid").FillAsync("7a3fa0");
        await Press(main, "See the next six weeks").ClickAsync();
        await Press(main, "Save").ClickAsync();
        await Expect(main.Locator(".its-bin", new() { HasText = "Purple" })).ToBeVisibleAsync();

        // The calendar has them, by name too.
        await page.GotoAsync(new Uri(foyer.Address, $"calendar?view=month&day={In(1)}").ToString());
        await Expect(main.Locator("#day")).ToContainTextAsync("Bins collected");
        await page.GotoAsync(new Uri(foyer.Address, "around").ToString());
        await Expect(main.Locator("#around")).ToContainTextAsync("Bins collected");
        Assert.Empty(problems);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_file_too_big_is_said_so(bool javascript)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["tablinum"], () => [new TablinumModule()], null);
        using var api = await foyer.ApiAsync("parent");
        using var made = await api.PostAsJsonAsync("/tablinum/v1/things", new { name = "Dishwasher" }, Ct);
        var thing = JsonDocument.Parse(await made.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetString();
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = javascript });
        await page.GotoAsync(new Uri(foyer.Address, $"tablinum/things/{thing}").ToString());
        var sent = 0;
        page.Request += (_, r) => { if (r.Method == "POST") sent++; };
        async Task ChooseAsync(int bytes)
        {
            if (!await page.GetByLabel("File").IsVisibleAsync()) await page.GetByText("Add a paper").ClickAsync();
            var file = new byte[bytes];
            Manual.CopyTo(file, 0);
            await page.GetByLabel("File").SetInputFilesAsync(new FilePayload { Name = "manual.pdf", MimeType = "application/pdf", Buffer = file });
        }

        await ChooseAsync(11 * 1024 * 1024);
        if (javascript) await Expect(page.Locator("#paper-error")).ToHaveTextAsync("That file is bigger than 10 MB.");
        await Press(page.Locator("#papers"), "Add").ClickAsync();
        await Expect(page.Locator("#paper-error")).ToHaveTextAsync("That file is bigger than 10 MB.");
        if (javascript)
        {
            Assert.Equal(0, sent);
            await ChooseAsync(1000);
            await Expect(page.Locator("#paper-error")).ToBeEmptyAsync();
            await Press(page.Locator("#papers"), "Add").ClickAsync();
            await Expect(page.Locator("#papers a", new() { HasText = "Manual" })).ToBeVisibleAsync();
            return;
        }

        // More than the server takes at all: still a page.
        await ChooseAsync(35 * 1024 * 1024);
        await Press(page.Locator("#papers"), "Add").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("That file is too big");
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
    }

    /// <summary>A lived-in house on a small phone, a phone and a computer. With TABLINUM_SHOTS set to a folder it also takes pictures, light and dark.</summary>
    [Fact]
    public async Task No_page_is_wider_than_its_screen()
    {
        var folder = Environment.GetEnvironmentVariable("TABLINUM_SHOTS");
        await using var foyer = await Arrangement.StartAsync(services, false, ["tablinum"], () => [new TablinumModule()], null);
        using var api = await foyer.ApiAsync("parent");
        async Task<string> Add(string path, object what)
        {
            using var answer = await api.PostAsJsonAsync("/tablinum/v1/" + path, what, Ct);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, text);
            var said = JsonDocument.Parse(text).RootElement;
            return said.TryGetProperty("id", out var id) ? id.GetString()! : "";
        }

        using (await foyer.SignInAsync("robin")) { }
        var robin = (await api.GetFromJsonAsync<JsonElement>("/tablinum/v1/people", Ct)).GetProperty("people")[0].GetProperty("id").GetString();
        object Months(int n) => new { every = new { count = n, unit = "UNIT_MONTHS" } };
        var dishwasher = await Add("things", new { name = "Dishwasher", place = "Kitchen", kind = "THING_KIND_APPLIANCE", make = "Brightwash", model = "BW-60", serial = "BW60-004417", boughtOn = "2024-03-14", boughtFrom = "Example Appliances", warrantyUntil = In(9), notes = "The top rack drops if both sides aren't clicked in." });
        var hood = await Add("things", new { name = "Rangehood", place = "Kitchen", kind = "THING_KIND_APPLIANCE", make = "Airlift", model = "AL-900" });
        var alarms = await Add("things", new { name = "Smoke alarms", place = "Whole house", kind = "THING_KIND_BUILDING" });
        var gutters = await Add("things", new { name = "Gutters", place = "Outside", kind = "THING_KIND_OUTDOORS" });
        await Add("things", new { name = "Lawn", place = "Outside", kind = "THING_KIND_OUTDOORS" });
        await Add($"things/{dishwasher}/papers", new { kind = "PAPER_KIND_MANUAL", content = Manual });
        await Add($"things/{dishwasher}/papers", new { kind = "PAPER_KIND_RECEIPT", name = "Receipt, Example Appliances", content = Manual });
        await Add($"things/{hood}/papers", new { kind = "PAPER_KIND_MANUAL", content = Manual });
        var filter = await Add("consumables", new { name = "Rangehood filter", size = "AL-900, 60 cm", note = "Sold in pairs" });
        var battery = await Add("consumables", new { name = "Battery", size = "9V", left = 6 });
        var plumber = await Add("trades", new { name = "Pip's Plumbing", does = "Plumber", phone = "07 5550 0100", note = "Rings before coming." });
        await Add("trades", new { name = "Topline Roofing", does = "Roofer", phone = "07 5550 0111" });
        var clean = await Add("jobs", new { thingId = dishwasher, name = "Clean the filter", schedule = Months(3), nextDue = In(0), minutes = 10, tools = "A soft brush", manualPage = 24, steps = new[] { "Lift out the lower rack.", "Turn the filter to the left and pull it up.", "Rinse it under the tap, and brush off the grease.", "Put it back and turn it until it clicks." } });
        await Add("jobs", new { thingId = alarms, name = "Test the smoke alarms", schedule = Months(1), nextDue = In(-3), personId = robin, minutes = 5, steps = new[] { "Hold the button on each one until it beeps." }, uses = new[] { new { consumableId = battery, amount = 4 } } });
        await Add("jobs", new { thingId = hood, name = "Replace the filter", schedule = Months(6), nextDue = In(14), minutes = 15, uses = new[] { new { consumableId = filter, amount = 2 } } });
        await Add("jobs", new { thingId = gutters, name = "Clear the gutters", schedule = new { yearly = new { month = 10, day = 1 } }, minutes = 90 });
        await Add("work", new { thingId = dishwasher, what = "Replaced the drain pump", doneOn = In(-40), tradeId = plumber, costCents = 24000, note = "Under the sink for an hour. A year's warranty on the pump." });

        object Weekly(int weeks, int from) => new { every = new { weeks, known = In(from), day = "BIN_WEEKDAY_" + DateOnly.ParseExact(In(1), "yyyy-MM-dd", null).DayOfWeek.ToString().ToUpperInvariant() } };
        var red = await Add("bins", new { name = "Red", lid = "#d5224f", holds = "General waste", count = 1, yes = new[] { "Nappies", "Soft plastic and anything that can't go in another" }, no = new[] { "Batteries", "Paint" }, schedule = Weekly(1, 1) });
        await Add("bins", new { name = "Yellow", lid = "#f2be22", holds = "Recycling", count = 2, schedule = Weekly(2, 1) });
        await Add("bins", new { name = "Green", lid = "#27b981", holds = "Garden waste", count = 1, gardenWaste = true, onlyIfFull = true, schedule = Weekly(1, 1) });
        await Add("bins", new { name = "Glass and bottles", lid = "#7a3fa0", body = "#2b2e30", holds = "Glass", count = 1, schedule = Weekly(4, 1) });

        // Not for a thing: booked, to be asked about, and done once. And what's in several rooms.
        object Once() => new { once = new { } };
        var pests = await Add("jobs", new { name = "Pest control", schedule = Months(12), nextDue = In(2), booking = new { on = In(5), from = "09:00", until = "11:00", tradeName = "Ant & Co", tradePhone = "07 5550 0199", note = "Clear the kitchen benches. Put the bowls away.", costCents = 18000 } });
        var termites = await Add("jobs", new { name = "Termite inspection", schedule = Months(12), nextDue = In(2), booking = new { on = In(0), tradeName = "Ant & Co" } });
        var couch = await Add("jobs", new { name = "Move the couch", place = "Hallway", schedule = Once(), nextDue = In(-1) });
        using (await api.PostAsJsonAsync($"/tablinum/v1/jobs/{couch}:finish", new { round = "0", doneOn = In(-1) }, Ct)) { }
        var sensors = await Add("things", new { name = "Sensors", place = "Whole house", kind = "THING_KIND_BUILDING" });
        await Add($"things/{alarms}/rooms", new { names = new[] { "Hallway", "Main bedroom", "Study" }, batteryId = battery, batteryCount = 1 });
        await Add($"things/{sensors}/rooms", new { names = new[] { "Laundry", "Study" }, batteryName = "AAA battery", batteryCount = 2 });
        await Add("jobs", new { thingId = sensors, name = "Wipe the sensors", schedule = new { whenNeeded = new { } } });
        var round = await Add("jobs", new { thingId = alarms, name = "Check alarms and sensors", schedule = Months(6), nextDue = In(1), also = new { things = new[] { new { thingId = sensors } } } });
        var rooms = (await api.GetFromJsonAsync<JsonElement>("/tablinum/v1/rooms", Ct)).GetProperty("rooms").EnumerateArray().Select(r => r.GetProperty("id").GetString()!).ToArray();
        foreach (var (room, result, note) in new[] { (rooms[2], "FINE", ""), (rooms[3], "BATTERY_CHANGED", ""), (rooms[4], "NEEDS_SOMETHING", "New bracket") }) using (var said = await api.PostAsJsonAsync($"/tablinum/v1/jobs/{round}:checkRoom", new { round = "0", roomId = room, result = "ROOM_RESULT_" + result, note }, Ct)) Assert.True(said.IsSuccessStatusCode);
        using (await api.PostAsJsonAsync($"/tablinum/v1/rooms/{rooms[0]}:lowBattery", new { }, Ct)) { }

        string[] pages = ["", "attention", "around", "around?who=me", "tablinum/bins", "tablinum/bins/setup", $"tablinum/bins/{red}", $"tablinum/bins/days/{In(1)}", "settings/apps/tablinum", "tablinum/things", $"tablinum/things/{dishwasher}", "tablinum/things/new", "tablinum/papers", "tablinum/upkeep", $"tablinum/upkeep/{clean}", $"tablinum/upkeep/{clean}/edit", "tablinum/consumables", "tablinum/trades", $"tablinum/trades/{plumber}", $"tablinum/upkeep/{pests}", $"tablinum/upkeep/{termites}", $"tablinum/upkeep/{couch}", $"tablinum/upkeep/{round}", $"tablinum/things/{alarms}", "tablinum/low", $"tablinum/rooms/{rooms[0]}", "tablinum/upkeep/done", $"tablinum/upkeep/new?start=alarm-test&on={In(4)}", $"calendar?view=month&day={In(5)}", $"calendar?view=week&first={In(5)}"];
        string[] names = ["home", "attention", "around", "around-mine", "bins", "bins-setup", "bin", "bin-day", "settings", "things", "thing", "thing-new", "papers", "upkeep", "job", "job-edit", "consumables", "trades", "trade", "pests", "termites", "once", "round", "rooms", "low", "room-edit", "done", "start", "month", "week"];
        foreach (var (size, width) in new[] { ("narrow", 320), ("phone", 390), ("desktop", 1280), ("wide", 1440) })
        {
            foreach (var theme in string.IsNullOrEmpty(folder) ? [ColorScheme.Light] : new[] { ColorScheme.Light, ColorScheme.Dark })
            {
                var page = await SignInAsync(foyer, "alex", new() { ColorScheme = theme, ViewportSize = new() { Width = width, Height = string.IsNullOrEmpty(folder) ? width > 1000 ? 1000 : 1500 : width > 1000 ? 1500 : 3000 } });
                foreach (var (path, name) in pages.Zip(names))
                {
                    await page.GotoAsync(new Uri(foyer.Address, path).ToString());
                    Assert.True(await WideAsync() <= width, $"{name} is {await WideAsync()} wide on {size}");
                    if (!string.IsNullOrEmpty(folder)) await File.WriteAllBytesAsync(Path.Combine(folder, $"{size}-{theme.ToString().ToLowerInvariant()}-{name}.png"), await page.ScreenshotAsync(new() { FullPage = true }), Ct);
                    // And with everything on it opened.
                    await page.EvaluateAsync("document.querySelectorAll('#app details').forEach(d => d.open = true)");
                    Assert.True(await WideAsync() <= width, $"{name}, opened, is {await WideAsync()} wide on {size}");
                    await page.EvaluateAsync("document.querySelectorAll('#app details').forEach(d => d.open = !!d.closest('main'))");
                    if (!string.IsNullOrEmpty(folder) && (name is "pests" or "start" or "round" or "rooms")) await File.WriteAllBytesAsync(Path.Combine(folder!, $"{size}-{theme.ToString().ToLowerInvariant()}-{name}-open.png"), await page.ScreenshotAsync(new() { FullPage = true }), Ct);
                }

                await page.Context.CloseAsync();
                Task<int> WideAsync() => page.EvaluateAsync<int>("document.documentElement.scrollWidth");
            }
        }
    }

    [Fact]
    public async Task A_refused_form_goes_to_the_first_thing_wrong()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["tablinum"], () => [new TablinumModule()], null);
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = Landing.Width, Height = Landing.Height }, HasTouch = true });
        Assert.Fail("<b>On purpose</b> | `to see it said`");
        await page.GotoAsync(new Uri(foyer.Address, "tablinum/things/new").ToString());
        await Press(page.Locator("#main"), "Save").ClickAsync();
        await page.LandsOnAsync("#form-name");

        // Space opens a list, and Save pressed twice with it would: what's wrong with it has the focus, and not the list.
        await page.Locator("#form-name").FillAsync("Dishwasher");
        await Press(page.Locator("#main"), "Save").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Dishwasher");
        await page.GotoAsync(new Uri(foyer.Address, "tablinum/upkeep/new").ToString());
        await page.Locator("#form-name").FillAsync("Clean the filter");
        await page.Locator("#form-thing").EvaluateAsync("list => list.options[list.selectedIndex].value = 'none of them'");
        await Press(page.Locator("#main"), "Save").ClickAsync();
        await Expect(page.Locator("#form-thing-error")).Not.ToBeEmptyAsync();
        await page.LandsOnAsync("#form-thing-error");
    }
}
