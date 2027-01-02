using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>Down the garden, where there's no reception.</summary>
public class OfflineGardenTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string Day(int fromToday) => DateTime.UtcNow.AddHours(10).AddDays(fromToday).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static ILocator Button(IPage page, string name) => page.GetByRole(AriaRole.Button, new() { Name = name });

    private static async Task<JsonNode> ReadAsync(HttpClient api, string path) => (await api.GetFromJsonAsync<JsonNode>("/potager/v1/" + path, Ct))!;

    private static async Task<string> AddAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, said);
        return (string?)JsonNode.Parse(said)!["id"] ?? "";
    }

    /// <summary>A bed to water with tomatoes in it, someone signed in on a phone, and the garden kept on it.</summary>
    private async Task<(Arrangement Foyer, HttpClient Api, IPage Page, string Planting)> StartAsync(string who = "alex")
    {
        var foyer = await Arrangement.StartAsync(services, false, ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        var api = await foyer.ApiAsync("parent");
        var tomatoes = (string)(await ReadAsync(api, "plants"))["plants"]!.AsArray().First(p => (string)p!["name"]! == "Tomatoes")!["id"]!;
        var bed = await AddAsync(api, "beds", new { name = "Back fence", waterEveryDays = 1 });
        var planting = await AddAsync(api, "plantings", new { plantId = tomatoes, bedId = bed, startedOn = Day(-95), readyOn = Day(-1) });

        var context = await browser.Chromium.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(who);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        await page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }");
        await HoldsAsync(page, "async planting => { const kept = await caches.open('foyer-pages-v1'); for (const at of ['garden', 'jobs', 'plants', 'harvests', 'harvests/new', planting && 'plantings/' + planting]) if (at && !await kept.match('/potager/' + at)) return false; return true; }", planting);
        return (foyer, api, page, planting);
    }

    /// <summary>WaitForFunction takes a promise itself as true.</summary>
    private static async Task HoldsAsync(IPage page, string check, object? arg = null, int seconds = 30)
    {
        for (var tries = 0; !await NowAsync(); tries++)
        {
            Assert.True(tries < seconds * 5, $"Still not true after {seconds} seconds: {check}");
            await Task.Delay(200, Ct);
        }

        async Task<bool> NowAsync()
        {
            try { return await page.EvaluateAsync<bool>(check, arg); }
            catch (PlaywrightException e) when (e.Message.Contains("Execution context was destroyed", StringComparison.Ordinal)) { return false; } // reloading: ask the next one
        }
    }

    private static Task GoAsync(Arrangement foyer, IPage page, string path) => page.GotoAsync(new Uri(foyer.Address, "/potager/" + path).ToString());

    /// <summary>As it is without a connection, so in the page that's open. None are kept unless they're asked for.</summary>
    private static async Task PicturesAsync(IPage page, string called)
    {
        if (Environment.GetEnvironmentVariable("SHOTS") is not { } shots) return;
        foreach (var (width, scheme) in new[] { (1280, ColorScheme.Dark), (1280, ColorScheme.Light), (390, ColorScheme.Dark), (390, ColorScheme.Light) })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await page.SetViewportSizeAsync(width, 844);
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"spray-offline-{called}-{width}-{scheme}.png"), FullPage = true });
        }
    }

    private static async Task BackAsync(IPage page)
    {
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await HoldsAsync(page, "async () => JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').length === 0");
        await Expect(page.Locator("html[data-saved]")).ToHaveCountAsync(0);
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task With_no_connection_the_garden_jobs_and_plants_still_open()
    {
        var (foyer, api, page, planting) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await page.Context.SetOfflineAsync(true);
        foreach (var (path, has) in new[] { ("garden", "Tomatoes"), ("jobs", "Water Back fence"), ("plants", "Start now"), ("harvests", "Record a harvest"), ("harvests/new?planting=" + planting, "Tomatoes, Back fence"), ("plantings/new", "Plant something"), ("plantings/" + planting, "Finished with it?") })
        {
            await GoAsync(foyer, page, path);
            await Expect(page.Locator("main")).ToContainTextAsync(has);
            await Expect(page.Locator("#offline-bar")).ToContainTextAsync("You're offline. Saved");
        }

        // What can't wait says so, and another season isn't this one under its name.
        await Expect(Button(page, "Needs a connection").First).ToBeDisabledAsync();
        await GoAsync(foyer, page, "harvests?on=2020-01-01");
        await Expect(page.Locator("h1")).ToHaveTextAsync("You're offline");
    }

    [Fact]
    public async Task A_job_ticked_offline_is_ticked_once_when_foyer_answers()
    {
        var (foyer, api, page, _) = await StartAsync("child-robin");
        await using var __ = foyer;
        using var ___ = api;
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "jobs");
        await Button(page, "Done: Water Back fence").ClickAsync();
        await Expect(page.GetByText("Done, waiting to send")).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(page.GetByText("Done, waiting to send")).ToHaveCountAsync(1);
        Assert.Empty((await ReadAsync(api, "jobs"))["doneToday"]!.AsArray());
        await BackAsync(page);
        Assert.Equal("Water Back fence", (string)Assert.Single((await ReadAsync(api, "jobs"))["doneToday"]!.AsArray())!["title"]!);
        await Expect(Button(page, "Undo: Water Back fence")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_harvest_recorded_offline_arrives_once_and_belongs_to_who_picked()
    {
        var (foyer, api, page, planting) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await page.Context.SetOfflineAsync(true);
        // Two from the one kept form are two harvests. What's missing is asked for here, not found out later.
        foreach (var amount in (string[])["1.5", "2"])
        {
            await GoAsync(foyer, page, "harvests/new?planting=" + planting);
            await Expect(page.Locator("#what option:checked")).ToHaveTextAsync("Tomatoes, Back fence");
            await Button(page, "Save").ClickAsync();
            await Expect(page.Locator("#amount:invalid")).ToBeVisibleAsync();
            await page.GetByLabel("How much").FillAsync(amount);
            await page.GetByRole(AriaRole.Radio, new() { Name = "Kilograms" }).CheckAsync();
            await Button(page, "Save").ClickAsync();
            await Expect(page.Locator("main")).ToContainTextAsync($"Picked: Tomatoes, Back fence, {amount} kilograms");
        }

        await BackAsync(page);
        var harvests = (await ReadAsync(api, "harvests"))["harvests"]!.AsArray();
        Assert.Equal([1.5, 2], harvests.Select(h => (double)h!["amount"]!).Order());
        Assert.All(harvests, h => Assert.Equal((Day(0), "alex"), ((string)h!["pickedOn"]!, (string)h["pickedBy"]!)));
    }

    [Fact]
    public async Task Sprayed_offline_then_the_tomatoes_say_no_picking()
    {
        var (foyer, api, page, planting) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await AddAsync(api, "spray-products", new { name = "Copper", withholdingDays = 2 });
        await AddAsync(api, "spray-products", new { name = "Shed oil" });
        await page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }");
        await HoldsAsync(page, "async () => (await (await (await caches.open('foyer-pages-v1')).match('/potager/spray/new'))?.text())?.includes('Copper')");
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "spray/new");
        // Asked for only when the label's days aren't known, and nothing's kept without them.
        await page.GetByLabel("What").SelectOptionAsync(new SelectOptionValue { Label = "Shed oil · no days before picking recorded" });
        await page.GetByLabel("Back fence").CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#days:invalid")).ToBeVisibleAsync();
        await page.GetByLabel("What").SelectOptionAsync(new SelectOptionValue { Label = "Copper · 2 days before picking" });
        await Expect(page.Locator("#days")).ToBeHiddenAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Sprayed: Copper, Back fence");
        // It was ready when the page was kept.
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Ready to pick");
        await PicturesAsync(page, "garden");
        // Where there's something to pick, too. The home may have other days by now, so it says whose these are.
        await GoAsync(foyer, page, "jobs");
        await Expect(page.Locator("main")).ToContainTextAsync("by the days this phone has. The spray is waiting to send.");
        await Expect(page.Locator("main")).ToContainTextAsync("Tomatoes: not to be picked yet");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Pick tomatoes");
        await PicturesAsync(page, "jobs");

        // The same day as the server will say, before it has heard.
        var until = DateTime.UtcNow.AddHours(10).AddDays(3).ToString("dddd d MMMM", System.Globalization.CultureInfo.GetCultureInfo("en-AU"));
        await GoAsync(foyer, page, "harvests/new?planting=" + planting);
        await Expect(page.Locator("#what option:checked")).ToContainTextAsync("No picking until at least " + until);
        await GoAsync(foyer, page, "plantings/" + planting);
        await Expect(page.Locator("main")).ToContainTextAsync("No picking until at least " + until);
        await PicturesAsync(page, "planting");
        Assert.Empty((await ReadAsync(api, "sprays"))["sprays"]?.AsArray() ?? []);
        await BackAsync(page);
        var held = Assert.Single((await ReadAsync(api, "sprays"))["noPicking"]!.AsArray())!;
        Assert.Equal((Day(3), planting), ((string)held["until"]!, (string)held["plantingId"]!));
        await GoAsync(foyer, page, "plantings/" + planting);
        await Expect(page.Locator("main")).ToContainTextAsync("No picking until " + until);
    }

    /// <summary>Foyer is still doing it, from a page that was left: it stays on the phone, which isn't offline, and goes at the next look.</summary>
    [Fact]
    public async Task A_change_thats_still_being_done_is_kept_and_sent_again()
    {
        var (foyer, api, page, _) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var oil = await AddAsync(api, "spray-products", new { name = "Shed oil", withholdingDays = 4 });
        await page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }");
        await HoldsAsync(page, "async () => (await (await (await caches.open('foyer-pages-v1')).match('/potager/spray/new'))?.text())?.includes('Shed oil')");
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "spray/new");
        await page.GetByLabel("What").SelectOptionAsync(new SelectOptionValue { Label = "Shed oil · 4 days before picking" });
        await page.GetByLabel("Back fence").CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Sprayed: Shed oil, Back fence");
        var id = await page.EvaluateAsync<string>("() => JSON.parse(localStorage.getItem('foyer.outbox'))[0].id");
        var data = foyer.Front.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        // As a container that's doing it writes it down, and then stops.
        await using (var going = data.CreateCommand($"INSERT INTO home.sent_changes (id, received_at, sent_by, under_way_at) SELECT '{id}', now(), subject, now() FROM home.people WHERE subject IS NOT NULL LIMIT 1")) Assert.Equal(1, await going.ExecuteNonQueryAsync(Ct));

        var answer = page.WaitForResponseAsync(r => r.Request.Method == "POST" && r.Status == 503);
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await answer;
        Assert.Equal(1, await page.EvaluateAsync<int>("() => JSON.parse(localStorage.getItem('foyer.outbox')).length"));
        await HoldsAsync(page, "async () => JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').length === 0", null, 90);
        Assert.Equal(oil, (string)Assert.Single((await ReadAsync(api, "sprays"))["sprays"]!.AsArray())!["productId"]!);
    }

    /// <summary>What was sprayed was put away meanwhile. Nothing else would say that it was sprayed at all, so it stays until it's put right.</summary>
    /// <param name="gone">The connection has gone again, or is so slow that the saved form is shown: it's filled in all the same.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_spray_refused_when_its_sent_stays_and_is_put_right(bool gone)
    {
        var (foyer, api, page, _) = await StartAsync();
        await using var _1 = foyer;
        using var _2 = api;
        var copper = await AddAsync(api, "spray-products", new { name = "Copper", withholdingDays = 2 });
        await AddAsync(api, "spray-products", new { name = "Shed oil", withholdingDays = 4 });
        await page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }");
        await HoldsAsync(page, "async () => (await (await (await caches.open('foyer-pages-v1')).match('/potager/spray/new'))?.text())?.includes('Shed oil')");
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "spray/new");
        await page.GetByLabel("What").SelectOptionAsync(new SelectOptionValue { Label = "Copper · 2 days before picking" });
        await page.GetByLabel("Back fence").CheckAsync();
        await page.GetByLabel("Note").FillAsync("Both sides");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Sprayed: Copper, Back fence");
        (await api.DeleteAsync("/potager/v1/spray-products/" + copper, Ct)).EnsureSuccessStatusCode();
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await HoldsAsync(page, "async () => JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').some(c => c.why)");

        await GoAsync(foyer, page, "spray");
        await Expect(page.Locator("main")).ToContainTextAsync("Not saved yet: Sprayed: Copper, Back fence. It's been removed. Choose another.");
        if (gone) await page.Context.SetOfflineAsync(true);
        await page.GetByRole(AriaRole.Link, new() { Name = "Put it right" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "Back fence" })).ToBeCheckedAsync();
        await Expect(page.GetByLabel("Note")).ToHaveValueAsync("Both sides");
        await page.GetByLabel("What").SelectOptionAsync(new SelectOptionValue { Label = "Shed oil · 4 days before picking" });
        // The connection goes again before it's saved, so it waits as well, and takes the first with it.
        await page.Context.SetOfflineAsync(true);
        await page.EvaluateAsync("window.dispatchEvent(new Event('offline'))");
        await Button(page, "Save").ClickAsync();
        await HoldsAsync(page, "async () => JSON.parse(localStorage.getItem('foyer.outbox')).length === 2");
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await HoldsAsync(page, "async () => JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').length === 0");
        Assert.Equal("Both sides", (string)Assert.Single((await ReadAsync(api, "sprays"))["sprays"]!.AsArray())!["note"]!);
    }

    [Fact]
    public async Task Planted_and_finished_offline_shows_on_the_garden_and_is_sent()
    {
        var (foyer, api, page, planting) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "plantings/new");
        await page.GetByLabel("What").SelectOptionAsync("Basil");
        await page.GetByLabel("Where").SelectOptionAsync("Back fence");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync(new Regex("Planted: Basil\\s*waiting to send"));
        await GoAsync(foyer, page, "plantings/" + planting);
        await page.GetByLabel("Went well").CheckAsync();
        await Button(page, "Finish").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Finished, waiting to send");
        await BackAsync(page);
        Assert.Equal("Basil", (string)Assert.Single((await ReadAsync(api, "plantings?growing=true"))["plantings"]!.AsArray())!["plantName"]!);
    }

    /// <summary>A date emptied by mistake is asked for on the spot: sent later, it would be the day it was sent.</summary>
    [Fact]
    public async Task A_day_is_asked_for_before_it_waits()
    {
        var (foyer, api, page, planting) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "plantings/new");
        await page.GetByLabel("What").SelectOptionAsync("Basil");
        await page.GetByLabel("Where").SelectOptionAsync("Back fence");
        await page.GetByLabel("When it went in").FillAsync("");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#started:invalid")).ToBeVisibleAsync();
        await GoAsync(foyer, page, "plantings/" + planting);
        await page.GetByLabel("Went well").CheckAsync();
        await page.Locator("#finished").FillAsync("");
        await Button(page, "Finish").ClickAsync();
        await Expect(page.Locator("#finished:invalid")).ToBeVisibleAsync();
        Assert.Equal("[]", await page.EvaluateAsync<string>("localStorage.getItem('foyer.outbox') ?? '[]'"));
    }

    /// <summary>The shell sends a page someone may no longer open to /denied, and what the phone kept of it goes; the rest stays.</summary>
    [Fact]
    public async Task A_page_someone_may_no_longer_open_leaves_their_phone()
    {
        var (foyer, api, page, _) = await StartAsync();
        await using var __ = foyer;
        using var ___ = api;
        const string Kept = "async path => !!(await (await caches.open('foyer-pages-v1')).match(path))";
        await HoldsAsync(page, Kept, "/potager/plantings/new");
        var alex = (await api.GetFromJsonAsync<JsonNode>("/v1/people", Ct))!["people"]!.AsArray().Single(p => (string)p!["name"]! == "alex")!["id"];
        (await api.PatchAsJsonAsync($"/v1/people/{(string)alex!}/access", new { changes = new Dictionary<string, bool> { ["potager.plan"] = false } }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }");
        await HoldsAsync(page, "async path => !(await (await caches.open('foyer-pages-v1')).match(path))", "/potager/plantings/new");
        Assert.True(await page.EvaluateAsync<bool>(Kept, "/potager/garden"));
    }

    [Fact]
    public async Task Signing_out_takes_the_saved_garden_with_it()
    {
        var (foyer, api, page, _) = await StartAsync();
        await using var __ = foyer;
        using var ___ = api;
        await page.Locator("#me > summary").ClickAsync();
        await Button(page, "Sign out").ClickAsync();
        await Expect(page.Locator("input[name=username]")).ToBeVisibleAsync();
        await page.Context.SetOfflineAsync(true);
        await GoAsync(foyer, page, "garden");
        await Expect(page.Locator("h1")).ToHaveTextAsync("You're offline");
    }
}
