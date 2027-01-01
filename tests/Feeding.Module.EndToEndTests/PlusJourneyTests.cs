using System.Net.Http.Json;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class PlusJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Logging_from_any_page(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/charts");
        if (script) await page.EvaluateAsync("window.same = true");
        var plus = page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Log" });
        if (width >= 1100)
        {
            // Every kind is in the row over the page, so there's no tab for it.
            await Expect(plus).ToBeHiddenAsync();
            await Expect(page.Locator(".round .six a:visible")).ToHaveCountAsync(8);
            await page.Locator(".round").GetByRole(AriaRole.Link, new() { Name = "Nappy" }).ClickAsync();
        }
        else
        {
            await plus.ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Log something" })).ToBeVisibleAsync();
            await visit.LooksRightAsync(Named("plus", script, width));
            await page.Locator(".quick:visible").GetByRole(AriaRole.Link, new() { Name = "Nappy" }).ClickAsync();
        }

        await page.Locator("input[name=wet][value='2']").CheckAsync(new() { Force = true });
        await visit.LooksRightAsync(Named("plus-nappy", script, width));
        await Button(page, "Save").ClickAsync();
        if (script)
        {
            // Still on the page it was opened over.
            await Expect(page.GetByText("Nappy recorded")).ToBeVisibleAsync();
            await Expect(page.Locator("dialog.fd-sheet")).ToBeHiddenAsync();
            await Expect(page).ToHaveURLAsync(app.Address + "feeding/charts");
            Assert.True(await page.EvaluateAsync<bool>("window.same === true"));
        }
        else await Expect(page.Locator("#today")).ToContainTextAsync("Wet M");

        using var api = await app.ApiAsync();
        Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
    }

    [Fact]
    public async Task The_sheet_closes_and_opens_again_afresh_and_its_boxes_are_its_own()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Notes = "Before" });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        // Over a page with a form of its own, whose boxes have the same names.
        await page.GotoAsync($"{app.Address}feeding/timeline/feed/{feed.Id}");
        var (plus, sheet) = (page.Locator("nav.tabs .plus"), page.Locator("dialog.fd-sheet"));
        await plus.ClickAsync();
        await sheet.GetByRole(AriaRole.Link, new() { Name = "Feed" }).ClickAsync();
        await sheet.GetByText("Notes", new() { Exact = true }).ClickAsync();
        await page.Keyboard.TypeAsync("In the sheet");
        await Expect(sheet.GetByLabel("Notes")).ToHaveValueAsync("In the sheet");
        // A tap beside it doesn't throw away what was typed. Close does.
        await page.Mouse.ClickAsync(195, 20);
        await Expect(sheet).ToBeVisibleAsync();
        // Nor does Escape, however often.
        for (var n = 0; n < 3; n++) await page.Keyboard.PressAsync("Escape");
        await Expect(sheet.GetByLabel("Notes")).ToHaveValueAsync("In the sheet");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await Expect(sheet).ToBeHiddenAsync();
        // Closing goes nowhere: long enough for a page to have come.
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        await Expect(page).ToHaveURLAsync($"{app.Address}feeding/timeline/feed/{feed.Id}");
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("Before");
        await plus.ClickAsync();
        await Expect(sheet.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Log something");
        await page.Keyboard.PressAsync("Escape");
        await Expect(sheet).ToBeHiddenAsync();
        await plus.ClickAsync();
        await Expect(sheet).ToBeVisibleAsync();
        await page.Mouse.ClickAsync(195, 20);
        await Expect(sheet).ToBeHiddenAsync();
    }

    [Fact]
    public async Task The_main_screen_filled_in()
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1");
        using var api = await app.ApiAsync();
        await using (var db = new Npgsql.NpgsqlConnection(app.Tables))
        {
            await db.OpenAsync(TestContext.Current.CancellationToken);
            await using var read = new Npgsql.NpgsqlCommand("""INSERT INTO "EnvironmentReadings" ("RecordedAt", "Channel", "SensorName", "TemperatureCelsius", "HumidityPercent", "Source") VALUES (now(), 1, 'Nursery', 20.4, 48, 'Ecowitt')""", db);
            await read.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, BreastMinutes = 12, Formula = true, FormulaMl = 110, Time = Rest.Ago(3.5) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Time = Rest.Ago(6.5) });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(3), EndTime = Rest.Ago(1.2) });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(1) });
        var egg = await api.FoodAsync("Egg", allergen: true);
        var pear = await api.FoodAsync("Pear");
        foreach (var name in (string[])["Sesame", "Wheat", "Peanut", "Shellfish"]) await api.FoodAsync(name, allergen: true);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { egg.Id, pear.Id }, MealOfDay = MealOfDay.Lunch, TimeZone = "Australia/Brisbane" });
        foreach (var (width, dark) in new[] { (390, true), (390, false), (1280, true) })
        {
            await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
            await visit.LooksRightAsync($"main-{width}-{(dark ? "dark" : "light")}");
            // How it stands, what to log and the day so far, all without scrolling, as in today's app.
            var (sums, tabs) = (await visit.Page.Locator(".sums").BoundingBoxAsync(), await visit.Page.Locator("nav.tabs").BoundingBoxAsync());
            Assert.True(sums!.Y + sums.Height <= (width == 390 ? tabs!.Y : 844), $"The day so far ends at {sums.Y + sums.Height}, and the tabs begin at {tabs!.Y}.");
            var cell = visit.Page.Locator("details.al", new() { HasText = "Egg" });
            await cell.Locator("summary").ClickAsync();
            await Expect(cell).ToContainTextAsync("Last had today");
            await visit.LooksRightAsync($"main-open-{width}-{(dark ? "dark" : "light")}");
            if (width == 390) continue;
            // One tap from what it's been since to logging the next.
            await visit.Page.Locator("#live-last").GetByRole(AriaRole.Link, new() { Name = "Last feed" }).ClickAsync();
            await Expect(visit.Page.GetByRole(AriaRole.Heading, new() { Name = "Log a feed" })).ToBeVisibleAsync();
        }
    }

    [Theory, InlineData(390, true), InlineData(390, false), InlineData(320, true), InlineData(1024, true), InlineData(1024, false)]
    public async Task Log_stands_out_from_the_other_tabs(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        // What's filled: a tile over its name on a phone, and all of it where the tabs are at the top.
        const string Look = """
            () => {
              const wide = innerWidth >= 800, of = t => { const s = getComputedStyle(wide ? t : t.querySelector('span')), r = (wide ? t : t.querySelector('span')).getBoundingClientRect(); return { on: s.backgroundColor, ring: s.boxShadow, width: r.width, height: r.height, top: r.top }; };
              const log = document.querySelector('nav.tabs .plus'), rest = [...document.querySelectorAll('nav.tabs .tab:not(.plus)')].filter(t => t.offsetWidth);
              const mine = of(log), bar = document.querySelector('nav.tabs').getBoundingClientRect();
              return [log.innerText.trim(), mine.on, rest.every(t => of(t).on === 'rgba(0, 0, 0, 0)'), Math.min(mine.width, mine.height) >= 44, mine.top < bar.top, mine.ring, [3, 23, 43].every(y => log.contains(document.elementFromPoint(log.getBoundingClientRect().left + log.offsetWidth / 2, mine.top + Math.min(y, mine.height - 2))))].join('|');
            }
            """;
        foreach (var child in (int[])[1, 2])
        {
            await page.GotoAsync($"{app.Address}feeding/charts?baby={child}");
            var look = (await page.EvaluateAsync<string>(Look)).Split('|');
            Assert.Equal(("Log", dark ? "rgb(255, 157, 125)" : "rgb(142, 46, 46)", "true", "true", width < 800 ? "true" : "false"), (look[0], look[1], look[2], look[3], look[4]));
            // None of it is under the page.
            Assert.Equal("true", look[6]);
            await visit.LooksRightAsync($"log-tab-{child}-{width}-{(dark ? "dark" : "light")}");
            // On its own page it's still that, and told from when it isn't.
            await page.GotoAsync($"{app.Address}feeding/log?baby={child}");
            var open = (await page.EvaluateAsync<string>(Look)).Split('|');
            Assert.Equal(look[..5], open[..5]);
            Assert.NotEqual(look[5], open[5]);
            await visit.LooksRightAsync($"log-tab-open-{child}-{width}-{(dark ? "dark" : "light")}");
        }
    }

    /// <summary>With a tab too many for a phone, the charts are under More there.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task The_plus_is_in_the_middle_of_a_phone(bool camera)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        if (!camera)
        {
            using var api = await app.ApiAsync();
            var ct = TestContext.Current.CancellationToken;
            var sam = (await api.GetFromJsonAsync<JsonElement>("/v1/people", ct)).GetProperty("people").EnumerateArray().Single(p => string.Equals(p.GetProperty("name").GetString(), "sam", StringComparison.OrdinalIgnoreCase)).GetProperty("id").GetString();
            using var changed = await api.PatchAsJsonAsync($"/v1/people/{sam}/access", new { changes = new Dictionary<string, bool> { ["feeding.camera"] = false } }, ct);
            Assert.True(changed.IsSuccessStatusCode);
            await Task.Delay(1500, ct); // What someone may do is a second old at most.
            await page.GotoAsync(app.Address + "feeding/today");
        }

        var plus = await page.Locator("nav.tabs .plus span").First.BoundingBoxAsync();
        Assert.InRange(plus!.X + plus.Width / 2, 194, 196);
        var tabs = page.Locator("nav.tabs");
        await Expect(tabs.GetByRole(AriaRole.Link, new() { Name = "Camera" })).ToBeVisibleAsync(new() { Visible = camera });
        await Expect(tabs.GetByRole(AriaRole.Link, new() { Name = "Charts" })).ToBeVisibleAsync(new() { Visible = !camera });
        await tabs.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Charts" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Charts", Level = 1 })).ToBeVisibleAsync();
        // The lit tab is where it was found, for those who can't see it too.
        await Expect(tabs.Locator("[aria-current=page]").Filter(new() { Visible = true })).ToHaveTextAsync(camera ? "More" : "Charts");
        await Expect(tabs.GetByRole(AriaRole.Link, new() { Name = camera ? "More" : "Charts" })).ToHaveCSSAsync("font-weight", "720");
        await visit.LooksRightAsync($"tabs-{(camera ? "camera" : "none")}");
        await page.SetViewportSizeAsync(1280, 844);
        await Expect(tabs.Locator("[aria-current=page]").Filter(new() { Visible = true })).ToHaveTextAsync("Charts");
        await Expect(tabs.GetByRole(AriaRole.Link, new() { Name = "Charts" })).ToBeVisibleAsync();
    }
}
