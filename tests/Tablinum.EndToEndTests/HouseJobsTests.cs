using System.Net.Http.Json;
using System.Text.Json;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Tablinum.EndToEndTests;

/// <summary>What's for the whole house and booked, and a walk from room to room, as a person would.</summary>
public class HouseJobsTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string In(int days) => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static ILocator Press(ILocator within, string name) => within.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private async Task<IPage> SignInAsync(Arrangement foyer, string username, bool javascript = true)
    {
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = javascript, ViewportSize = new() { Width = 390, Height = 844 }, HasTouch = true });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(username);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return page;
    }

    private static async Task<JsonElement> AddAsync(HttpClient api, string path, object what)
    {
        using var answer = await api.PostAsJsonAsync("/tablinum/v1/" + path, what, Ct);
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private static Task GoAsync(Arrangement foyer, IPage page, string path) => page.GotoAsync(new Uri(foyer.Address, path).ToString());

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Pest_control_from_the_calendar_to_its_certificate(bool split, bool javascript)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["tablinum"], () => [new TablinumModule()], null);
        var page = await SignInAsync(foyer, "alex", javascript);
        var main = page.Locator("#app");
        await GoAsync(foyer, page, $"calendar?view=month&day={In(1)}");
        await main.GetByRole(AriaRole.Link, new() { Name = "A job around the house" }).ClickAsync();
        await main.GetByRole(AriaRole.Link, new() { Name = "Pest control" }).ClickAsync();
        await Expect(page.GetByLabel("Job", new() { Exact = true })).ToHaveValueAsync("Pest control");
        await Expect(page.GetByLabel("What it's for")).ToHaveValueAsync("");
        await Expect(page.GetByLabel("Just once, on a day")).ToBeCheckedAsync();
        await page.GetByText("Somebody is booked to come").ClickAsync();
        await page.GetByLabel("Day", new() { Exact = true }).FillAsync(In(1));
        await page.GetByLabel("From", new() { Exact = true }).FillAsync("09:00");
        await page.GetByLabel("To", new() { Exact = true }).FillAsync("11:00");
        await page.GetByLabel("Who's coming").FillAsync("Ant & Co");
        await Press(main, "Save").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Pest control");
        await Expect(page.Locator("#booking")).ToContainTextAsync("Tomorrow, 9 am to 11 am");

        // Moved to today, in one step.
        await page.GetByText("Move it").ClickAsync();
        await page.Locator("#booking").GetByLabel("Day", new() { Exact = true }).FillAsync(In(0));
        await Press(page.Locator("#booking"), "Save").ClickAsync();
        await Expect(page.Locator("#booking dl")).ToContainTextAsync("Today, 9 am to 11 am");
        await GoAsync(foyer, page, $"calendar?view=month&day={In(0)}");
        await Expect(page.Locator("#day-on")).ToContainTextAsync("Pest control, booked");

        // Whoever was booked is who did it, until somebody says otherwise. Its certificate is kept with it.
        await GoAsync(foyer, page, "tablinum/upkeep");
        await main.GetByRole(AriaRole.Link, new() { Name = "Pest control" }).First.ClickAsync();
        await page.GetByText("Done another day").ClickAsync();
        await Expect(page.GetByLabel("Who did it").Locator("option:checked")).ToHaveTextAsync("Ant & Co");
        await page.GetByLabel("Cost, if any").FillAsync("180");
        await page.GetByLabel("A paper to keep").SetInputFilesAsync(new FilePayload { Name = "certificate.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4 made up"u8.ToArray() });
        await page.GetByLabel("Its name").FillAsync("Certificate");
        await Press(main, "Save as done").ClickAsync();
        await Expect(page.Locator(".said-done")).ToContainTextAsync("Pest control: done");
        await main.GetByRole(AriaRole.Link, new() { Name = "Pest control" }).First.ClickAsync();
        await Expect(main).ToContainTextAsync("$180");
        await Expect(page.Locator("#papers a", new() { HasText = "Certificate" })).ToBeVisibleAsync();
        await Expect(Press(main, "Done")).ToHaveCountAsync(0);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_round_and_a_low_battery(bool javascript)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["tablinum"], () => [new TablinumModule()], null);
        using var api = await foyer.ApiAsync("parent");
        var thing = (await AddAsync(api, "things", new { name = "Smoke alarms" })).GetProperty("id").GetString();
        var page = await SignInAsync(foyer, "alex", javascript);
        var main = page.Locator("#app");
        await GoAsync(foyer, page, $"tablinum/things/{thing}");
        await page.GetByText("Add rooms").ClickAsync();
        await page.GetByLabel("Rooms, one on each line").FillAsync("Hallway\nStudy\nLaundry");
        await page.GetByLabel("Its battery").FillAsync("9V battery");
        await Press(page.Locator("#rooms"), "Add").ClickAsync();
        await Expect(page.Locator("#rooms")).ToContainTextAsync("1 × 9V battery");
        await AddAsync(api, "jobs", new { thingId = thing, name = "Test them", schedule = new { every = new { count = 6, unit = "UNIT_MONTHS" } }, nextDue = In(0) });
        await GoAsync(foyer, page, "tablinum/upkeep");
        await main.GetByRole(AriaRole.Link, new() { Name = "Test them" }).First.ClickAsync();
        await Press(main, "Fine: Hallway").ClickAsync();
        await Expect(page.Locator("#rooms")).ToContainTextAsync("1 of 3");
        await Press(main, "Battery changed: Study").ClickAsync();
        await Expect(page.Locator("#rooms")).ToContainTextAsync("2 of 3");
        // What was said stays in its room's row: ".said" is Foyer's own, over the page.
        await Expect(page.Locator("[data-room=Study] .told")).ToHaveCSSAsync("position", "static");
        await page.Locator("#rooms summary").ClickAsync();
        await page.GetByLabel("What it needs").FillAsync("New bracket");
        await Press(page.Locator("#rooms"), "Save").ClickAsync();
        await Expect(page.Locator(".said-done")).ToContainTextAsync("Test them: done");
        await Expect(main).ToContainTextAsync("New bracket");

        // From Home, which room, one press.
        await GoAsync(foyer, page, "");
        await page.GetByRole(AriaRole.Link, new() { Name = "Low battery" }).ClickAsync();
        await Press(main, "Low battery: Laundry").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Change the battery");
        await Expect(main).ToContainTextAsync("Smoke alarms, Laundry");
        await Press(main, "Done").ClickAsync();
        await Expect(page.Locator(".said-done")).ToContainTextAsync("Change the battery: done");
    }

    [Fact]
    public async Task A_round_walked_with_no_connection_is_sent_afterwards()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["tablinum"], () => [new TablinumModule()], null, "--Push:Enabled=false");
        using var api = await foyer.ApiAsync("parent");
        var thing = (await AddAsync(api, "things", new { name = "Smoke alarms" })).GetProperty("id").GetString();
        await AddAsync(api, $"things/{thing}/rooms", new { names = new[] { "Hallway", "Study", "Laundry" }, batteryName = "9V battery", batteryCount = 1 });
        var job = (await AddAsync(api, "jobs", new { thingId = thing, name = "Test them", schedule = new { every = new { count = 6, unit = "UNIT_MONTHS" } }, nextDue = In(0) })).GetProperty("id").GetString();
        var page = await SignInAsync(foyer, "alex");
        await page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }");
        await HoldsAsync(page, "async job => !!(await (await caches.open('foyer-pages-v1')).match('/tablinum/upkeep/' + job))", job);
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, $"tablinum/upkeep/{job}");
        await Expect(page.Locator("#offline-bar")).ToContainTextAsync("You're offline. Saved");
        await Press(page.Locator("#rooms"), "Fine: Hallway").ClickAsync();
        await Press(page.Locator("#rooms"), "Battery changed: Study").ClickAsync();
        await Expect(page.Locator("[data-room=Hallway]")).ToContainTextAsync("Fine, waiting to be sent");
        await Expect(page.Locator("[data-room=Hallway] .told")).ToHaveCSSAsync("position", "static");
        // Opened again, they're still said.
        await GoAsync(foyer, page, $"tablinum/upkeep/{job}");
        await Expect(page.Locator("[data-room=Study]")).ToContainTextAsync("Battery changed, waiting to be sent");
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await HoldsAsync(page, "async () => JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').length === 0", null);
        await Expect(page.Locator("#rooms")).ToContainTextAsync("2 of 3");
        var rooms = (await api.GetFromJsonAsync<JsonElement>($"/tablinum/v1/jobs/{job}", Ct)).GetProperty("rooms").EnumerateArray().Select(r => r.TryGetProperty("result", out var said) ? said.GetString() : null);
        Assert.Equal(["ROOM_RESULT_FINE", "ROOM_RESULT_BATTERY_CHANGED"], rooms.Take(2));
    }

    /// <summary>WaitForFunction takes a promise itself as true.</summary>
    private static async Task HoldsAsync(IPage page, string check, object? arg)
    {
        for (var tries = 0; !await NowAsync(); tries++)
        {
            Assert.True(tries < 150, "Still not true after 30 seconds: " + check);
            await Task.Delay(200, Ct);
        }

        async Task<bool> NowAsync()
        {
            try { return await page.EvaluateAsync<bool>(check, arg); }
            catch (PlaywrightException e) when (e.Message.Contains("Execution context was destroyed", StringComparison.Ordinal)) { return false; } // reloading: ask the next one
        }
    }
}
