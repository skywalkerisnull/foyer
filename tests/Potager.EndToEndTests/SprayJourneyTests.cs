using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using Potager.Tests;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>Asking the phone whether it's a day to spray.</summary>
public class SprayJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_in_the_shed_is_typed_from_its_label_and_the_days_go_by_it(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        (foyer.Weather.Rain, foyer.Weather.Gust) = (0, 15);
        using var api = await foyer.ApiAsync("parent");
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();

        // Nobody has said where home is.
        await page.GotoAsync(new Uri(foyer.Address, "/potager/spray").ToString());
        await Expect(page.Locator("#outlook")).ToContainTextAsync("Can't say");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Choose where the weather comes from" })).ToHaveAttributeAsync("href", "/weather/place");
        if (script) await EachFitsAsync(foyer, context, "nowhere", "potager/spray", "potager/spray/products/new");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/spray-outlook", Ct))!["weatherAsOf"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);

        await page.GotoAsync(new Uri(foyer.Address, "/potager/spray").ToString());
        await Expect(page.Locator("#next .li").First).ToContainTextAsync("The weather looks suitable. The label decides");
        await page.GetByRole(AriaRole.Link, new() { Name = "Add one" }).TapAsync();
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Shed spray");
        await page.GetByLabel("Hours without rain afterwards").FillAsync("24");
        await page.GetByLabel("The label warns about bees").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).TapAsync();
        await page.GetByRole(AriaRole.Navigation, new() { Name = "For", Exact = true }).GetByRole(AriaRole.Link, new() { Name = "Shed spray" }).TapAsync();
        await Expect(page.Locator("#next .li").First).ToContainTextAsync("but bees are about by day");
        await page.GetByText("How this is worked out").TapAsync();
        await Expect(page.Locator("#worked-out")).ToContainTextAsync("the label of Shed spray");
        if (!script) return;
        var shed = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/spray-products", Ct))!["products"]![0]!["id"]!;
        await EachFitsAsync(foyer, context, "fine", "potager/spray", "potager/spray?for=" + shed, "potager/spray/products/" + shed);
    }

    /// <summary>What was sprayed is said wherever someone might pick it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sprayed_and_it_says_no_picking_where_its_picked(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        (foyer.Weather.Rain, foyer.Weather.Gust) = (0, 15);
        using var api = await foyer.ApiAsync("parent");
        async Task<string> AddAsync(string path, object body)
        {
            using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, said);
            return (string)JsonNode.Parse(said)!["id"]!;
        }

        static string Day(int fromToday) => DateTime.UtcNow.AddHours(10).AddDays(fromToday).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        async Task<string> PlantAsync(string plant, string bed) => await AddAsync("plantings", new { plantId = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/plants", Ct))!["plants"]!.AsArray().First(p => (string)p!["name"]! == plant)!["id"]!, bedId = bed, startedOn = Day(-60), readyOn = Day(0) });
        var area = await AddAsync("areas", new { name = "Garden", widthCm = 900, lengthCm = 600 });
        var bed = await AddAsync("beds", new { name = "Back bed", widthCm = 240, lengthCm = 120, placement = new { areaId = area, xCm = 200, yCm = 150 } });
        var tomatoes = await PlantAsync("Tomatoes", bed);
        await PlantAsync("Basil", bed);
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/spray-outlook", Ct))!["weatherAsOf"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);

        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        async Task GoAsync(string path) => await page.GotoAsync(new Uri(foyer.Address, "/potager/" + path).ToString());

        await GoAsync("spray/new");
        await Expect(page.Locator("main")).ToContainTextAsync("First add what you spray");
        await AddAsync("spray-products", new { name = "Shed oil", reapplyDays = 1 });
        await GoAsync("spray");
        await page.GetByRole(AriaRole.Button, new() { Name = "Tell me when" }).TapAsync();
        await Expect(page.Locator("#outlook")).ToContainTextAsync("You'll be told once");
        await page.GetByRole(AriaRole.Link, new() { Name = "I've sprayed" }).TapAsync();
        await page.GetByLabel("What", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Label = "Shed oil · no days before picking recorded" });
        // A tick box stands beside its words, in the middle of them.
        var (box, words) = (await page.Locator("[name=beds]").First.BoundingBoxAsync(), await page.Locator("[name=beds]+span").First.BoundingBoxAsync());
        Assert.InRange(words!.X - box!.X - box.Width, 8, 16);
        Assert.InRange(words.Y + words.Height / 2 - box.Y - box.Height / 2, -2, 2);
        await page.GetByText("Only some of what's in a bed").TapAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Tomatoes", Exact = true }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).TapAsync();
        await Expect(page.Locator("#days-error")).ToContainTextAsync("Give the days before picking from the label");
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "Tomatoes", Exact = true })).ToBeCheckedAsync();
        await page.GetByLabel("The label doesn't say").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).TapAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("check the label before picking");

        // The days are entered from there, and then there's a day.
        await page.GetByRole(AriaRole.Link, new() { Name = "Enter the days, for Tomatoes, Back bed" }).TapAsync();
        await page.GetByLabel("Days before picking").FillAsync("3");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).TapAsync();
        await Expect(page.Locator("#no-picking")).ToContainTextAsync("No picking until");
        foreach (var path in (string[])["garden", "beds/" + bed, "plantings/" + tomatoes, "harvests/new"])
        {
            await GoAsync(path);
            await Expect(page.Locator("main")).ToContainTextAsync("No picking until");
        }

        await page.GetByLabel("What", new() { Exact = true }).SelectOptionAsync("planting:" + tomatoes);
        await page.GetByLabel("How much").FillAsync("300");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).TapAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Picked too early: sprayed today with Shed oil, 3 days on the label.");
        await GoAsync("jobs");
        await Expect(page.Locator("main")).ToContainTextAsync("Spray again: Shed oil on Back bed");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Pick tomatoes");
        // The days were wrong, and somebody has to say whether they were for that one too.
        await GoAsync("spray");
        await page.Locator("a[href^='/potager/spray/products/']").First.TapAsync();
        await page.GetByLabel("Days before picking").FillAsync("7");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).TapAsync();
        await Expect(page.Locator("#asked")).ToContainTextAsync("Was this wrong before too?");
        var asking = new Uri(page.Url).AbsolutePath.TrimStart('/');
        if (script) await EachFitsAsync(foyer, context, "asked", asking, "potager/spray");
        await page.GetByRole(AriaRole.Button, new() { Name = "Yes, use 7 for it too" }).TapAsync();
        await Expect(page.Locator("#asked")).ToHaveCountAsync(0);
        await GoAsync("spray");
        await page.GetByRole(AriaRole.Link, new() { Name = "Remove Shed oil" }).TapAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Remove this spray?");
        if (script) await EachFitsAsync(foyer, context, "remove", new Uri(page.Url).AbsolutePath.TrimStart('/'));
        if (!script) return;
        // Only another bed asks how it came to be there.
        var other = await AddAsync("beds", new { name = "Trellis" });
        await GoAsync("plantings/" + tomatoes);
        await Expect(page.GetByLabel("It was always there")).ToBeHiddenAsync();
        await page.Locator("#bed").SelectOptionAsync(other);
        await Expect(page.GetByLabel("When did it move?")).Not.ToHaveValueAsync("");
        await page.GetByLabel("It was always there").CheckAsync();
        if (Environment.GetEnvironmentVariable("SHOTS") is { } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "spray-moved-390.png"), FullPage = true });
        // Moved, its day is there to be put right, until it's another bed again.
        await page.GetByLabel("It was always there").UncheckAsync();
        await page.Locator("#moved").EvaluateAsync("box => box.form.requestSubmit()");
        await Expect(page.Locator("#moved")).ToHaveCountAsync(0);
        await GoAsync("plantings/" + tomatoes);
        await Expect(page.GetByLabel("Moved here on")).ToBeVisibleAsync();
        await page.Locator("#bed").SelectOptionAsync(bed);
        await Expect(page.GetByLabel("Moved here on")).ToBeHiddenAsync();
        await AddAsync("spray-products", new { name = "Copper" });
        await AddAsync("beds", new { name = "Corner tree", kind = "BED_KIND_TREE" });
        await GoAsync("garden");
        // A tree with nothing under it has no line between its kind and what's next.
        await Expect(page.Locator("section").Filter(new() { HasText = "Corner tree" }).Locator("p.n+.li")).ToHaveCSSAsync("border-top-width", "0px");
        // Every bed after the first is parted from the one before, whether or not anything grows in it.
        await GoAsync("spray/new");
        await Expect(page.Locator("label:has([name=beds])")).ToHaveCountAsync(3);
        Assert.Equal(["0px", "1px", "1px"], await page.Locator("label:has([name=beds])").EvaluateAllAsync<string[]>("rows => rows.map(r => getComputedStyle(r).borderTopWidth)"));
        await EachFitsAsync(foyer, context, "diary", "potager/spray", "potager/spray/new", "potager/garden", "potager/beds/" + bed, "potager/plantings/" + tomatoes, "potager/harvests/new", "potager/harvests", "potager/jobs", "potager/spray/products/new");
    }

    /// <summary>Ripe by its dates, but only its label knows; and Mise, not answering, was told it was ready.</summary>
    [Fact]
    public async Task With_no_days_known_it_says_to_check_the_label_and_that_mise_may_still_list_it()
    {
        await using var mise = await Pantry.StartAsync();
        await using var foyer = await Arrangement.StartAsync(services, false, ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false", $"--Self:FrontUrl={mise.Url}/");
        using var api = await foyer.ApiAsync("parent");
        async Task<JsonNode> AddAsync(string path, object body)
        {
            using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, said);
            return JsonNode.Parse(said)!;
        }

        static string Day(int fromToday) => DateTime.UtcNow.AddHours(10).AddDays(fromToday).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var area = (string)(await AddAsync("areas", new { name = "Garden", widthCm = 900, lengthCm = 600 }))["id"]!;
        var bed = (string)(await AddAsync("beds", new { name = "Back bed", widthCm = 240, lengthCm = 120, placement = new { areaId = area, xCm = 200, yCm = 150 } }))["id"]!;
        var plant = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/plants", Ct))!["plants"]!.AsArray().First(p => (string)p!["name"]! == "Tomatoes")!["id"]!;
        var tomatoes = (string)(await AddAsync("plantings", new { plantId = plant, bedId = bed, startedOn = Day(-60), readyOn = Day(-9) }))["id"]!;
        // Some time ago, so that they're due to be picked again.
        await AddAsync("harvests", new { harvest = new { plantingId = tomatoes, amount = 500, unit = "HARVEST_UNIT_GRAM", pickedOn = Day(-8) }, putInPantry = true });
        Assert.True(mise.Ready("Tomatoes"));
        mise.Down = true;
        var product = (string)(await AddAsync("spray-products", new { name = "Shed oil" }))["id"]!;
        var spray = (string)(await AddAsync("sprays", new { spray = new { productId = product, bedIds = new[] { bed } }, labelDoesntSay = true }))["spray"]!["id"]!;

        var context = await browser.Chromium.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        string[] paths = ["", "potager/jobs", "potager/garden", "potager/spray?recorded=" + spray];
        foreach (var path in paths)
        {
            await page.GotoAsync(new Uri(foyer.Address, "/" + path).ToString());
            await Expect(page.Locator("main")).ToContainTextAsync(path.StartsWith("potager/spray", StringComparison.Ordinal) ? "Mise may still list tomatoes as ready in the garden." : "heck the label");
            await Expect(page.Locator("main")).Not.ToContainTextAsync("Ready to pick");
        }

        await EachFitsAsync(foyer, context, "label", paths);
    }

    /// <summary>An answer goes by the hour: a page left open asks again, and without a connection its yes doesn't stand.</summary>
    [Fact]
    public async Task A_page_left_open_doesnt_go_on_saying_yes()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        var context = await browser.Chromium.NewContextAsync();
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        await page.GotoAsync(new Uri(foyer.Address, "/potager/spray").ToString());
        async Task LeftAsync()
        {
            await page.EvaluateAsync("document.querySelector('#outlook h2').textContent = 'Left open'");
            await page.Clock.FastForwardAsync("01:00:30");
        }

        await LeftAsync();
        await Expect(page.Locator("#outlook .holds h2")).ToContainTextAsync("Can't say: nobody has said");
        // Its words are there before its scripts are, and the connection goes from a page that has both.
        await page.WaitForLoadStateAsync();
        await context.SetOfflineAsync(true);
        await LeftAsync();
        await Expect(page.Locator("#outlook h2:visible")).ToHaveTextAsync("Can't say: this was worked out earlier, and there's no connection.");
    }

    /// <summary>With none of the page's scripts started, its answer still comes down when its time is up, for a screen reader as well.</summary>
    [Fact]
    public async Task Without_its_scripts_an_answer_doesnt_outlast_its_hour()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        (foyer.Weather.Rain, foyer.Weather.Gust) = (0, 15);
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/spray-outlook", Ct))!["weatherAsOf"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        var context = await browser.Chromium.NewContextAsync(new() { ServiceWorkers = ServiceWorkerPolicy.Block, ReducedMotion = ReducedMotion.Reduce });
        context.SetDefaultTimeout(10_000);
        await context.RouteAsync("**/*.js*", route => route.AbortAsync());
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        await page.GotoAsync(new Uri(foyer.Address, "/potager/spray").ToString());
        Assert.Equal("undefined", await page.EvaluateAsync<string>("typeof foyer"));

        var old = page.GetByRole(AriaRole.Heading, new() { Name = "Can't say: this was worked out earlier. Load the page again." });
        await Expect(page.Locator("#outlook h2:visible")).ToContainTextAsync("The weather");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Next", Exact = true })).ToBeVisibleAsync();
        await Expect(old).ToHaveCountAsync(0);
        // To the turn of the hour, and then there, with nobody touching the page.
        var left = await page.EvaluateAsync<double[]>("[...document.querySelectorAll('.holds, .lapsed')].map(its => parseFloat(getComputedStyle(its).animationDuration))");
        Assert.All(left, seconds => Assert.InRange((seconds + DateTimeOffset.UtcNow.ToUnixTimeSeconds()) % 3600, 0, 60));
        await page.EvaluateAsync("document.getAnimations().forEach(its => its.currentTime = its.effect.getTiming().duration - 1500)");
        await Expect(page.Locator("#outlook h2:visible")).ToContainTextAsync("The weather");
        await Expect(old).ToBeVisibleAsync();
        await Expect(page.Locator("#outlook h2:visible")).ToHaveCountAsync(1);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Next", Exact = true })).ToHaveCountAsync(0);
        if (Environment.GetEnvironmentVariable("SHOTS") is { } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "spray-lapsed-1280.png"), FullPage = true });

        // Asked again, there's an answer again. One whose animation a browser drops has none.
        await page.GetByRole(AriaRole.Link, new() { Name = "Load the page again" }).ClickAsync();
        await Expect(old).ToHaveCountAsync(0);
        await page.EvaluateAsync("document.querySelectorAll('.holds, .lapsed').forEach(its => its.style.animation = 'none')");
        await Expect(old).ToBeVisibleAsync();
        await Expect(page.Locator("#outlook h2:visible")).ToHaveCountAsync(1);
    }

    /// <summary>On a phone and a desk, light and dark, nothing runs off the side. SHOTS names a folder to keep pictures in.</summary>
    private async Task EachFitsAsync(Arrangement foyer, IBrowserContext signedIn, string called, params string[] paths)
    {
        var (state, shots) = (await signedIn.StorageStateAsync(), Environment.GetEnvironmentVariable("SHOTS"));
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            await using var context = await browser.Chromium.NewContextAsync(new() { StorageState = state, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 1900 } });
            var page = await context.NewPageAsync();
            foreach (var (n, path) in paths.Index())
            {
                await page.GotoAsync(new Uri(foyer.Address, "/" + path).ToString());
                await Expect(page.Locator("h1").First).ToBeVisibleAsync();
                await page.EvaluateAsync("document.querySelectorAll('main details').forEach(d => d.open = true)");
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"/{path} runs off the side at {width}");
                if (shots is not null) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"spray-{called}-{width}-{scheme}-{n}.png") });
            }
        }
    }
}
