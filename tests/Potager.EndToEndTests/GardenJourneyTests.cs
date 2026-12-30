using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

[assembly: AssemblyFixture(typeof(Services))]
[assembly: AssemblyFixture(typeof(Potager.EndToEndTests.Browser))]

namespace Potager.EndToEndTests;

public sealed class Browser : IAsyncLifetime
{
    private readonly BrowserServer server = new();
    private IPlaywright playwright = null!;
    public IBrowser Chromium { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await server.StartAsync();
        playwright = await Playwright.CreateAsync();
        Chromium = await server.ConnectAsync(playwright);
    }

    public async ValueTask DisposeAsync()
    {
        playwright?.Dispose();
        await server.DisposeAsync();
    }
}

/// <summary>A bed, something in it, and what's picked ending up in the kitchen.</summary>
public partial class GardenJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private Task<Arrangement> StartAsync(bool split = false) =>
        Arrangement.StartAsync(services, split, ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], Arrangement.NoRounds);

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

    [Fact]
    public async Task A_refused_form_goes_to_the_first_thing_wrong()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = Landing.Width, Height = Landing.Height }, HasTouch = true });
        await page.GotoAsync(new Uri(foyer.Address, "/potager/beds/new").ToString());
        await page.Locator("#name").FillAsync("Back fence");
        await page.Locator("#water").FillAsync("99");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#water-error")).Not.ToBeEmptyAsync();
        await page.LandsOnAsync("#water");

        // A setting, in a group that's closed until it's asked for: why it was refused, with the group open under it. The same when the browser loads that page itself.
        await page.GotoAsync(new Uri(foyer.Address, "/settings/apps/potager").ToString());
        var row = page.Locator("[id='potager.sow_soon']");
        await Expect(row).ToBeHiddenAsync();
        await page.Locator("details.group").Filter(new() { Has = row }).Locator("summary").ClickAsync();
        await row.Locator("input[type=number]").EvaluateAsync("box => box.removeAttribute('max')");
        await row.Locator("input[type=number]").FillAsync("500");
        await row.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        for (var loaded = 0; loaded < 2; loaded++)
        {
            await page.LandsOnAsync("[id='potager.sow_soon-value']");
            await Expect(page.Locator("[id='potager.sow_soon-wrong']")).ToContainTextAsync("has to be from 7 to 90 days");
            await Expect(row).ToBeVisibleAsync();
            if (loaded == 0) await page.ReloadAsync();
        }
    }

    private static string Day(int fromToday) => DateTime.UtcNow.AddHours(10).AddDays(fromToday).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static ILocator Button(IPage page, string name) => page.GetByRole(AriaRole.Button, new() { Name = name });
    private static ILocator Link(IPage page, string name) => page.Locator("main").GetByRole(AriaRole.Link, new() { Name = name });
    private static ILocator Section(IPage page, string name) => page.Locator("main section").Filter(new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = name, Exact = true }) });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task From_an_empty_garden_to_the_pantry(bool script, bool split)
    {
        await using var foyer = await StartAsync(split);
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        await page.GotoAsync(new Uri(foyer.Address, "/potager/garden").ToString());
        await Expect(page.Locator("h1")).ToHaveTextAsync("Garden");

        await Link(page, "Only list the beds").ClickAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#name-error")).Not.ToBeEmptyAsync();
        await page.GetByLabel("Name").FillAsync("Back fence");
        await page.GetByLabel("Part shade").CheckAsync();
        await page.GetByLabel("Water every so many days").FillAsync("2");
        await Button(page, "Save").ClickAsync();
        await Expect(Section(page, "Back fence")).ToContainTextAsync("Nothing growing here");

        await Link(page, "Plant something in Back fence").ClickAsync();
        await page.GetByLabel("What").SelectOptionAsync("Tomatoes");
        await page.GetByLabel("When it went in").FillAsync(Day(-95));
        await page.GetByLabel("Expected ready").FillAsync(Day(-1));
        await Button(page, "Save").ClickAsync();
        await Expect(Section(page, "Back fence")).ToContainTextAsync("Tomatoes");
        await Expect(Section(page, "Back fence")).ToContainTextAsync("Nothing to climb yet");

        await page.Locator("nav.tabs a", new() { HasText = "Jobs" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Jobs");
        await Button(page, "Done: Water Back fence").ClickAsync();
        await Expect(Section(page, "Done today")).ToContainTextAsync("Water Back fence");
        await Button(page, "Undo: Water Back fence").ClickAsync();
        await Expect(Button(page, "Done: Water Back fence")).ToBeVisibleAsync();

        await Link(page, "Record it: Pick tomatoes").ClickAsync();
        await Expect(page.Locator("#what option:checked")).ToHaveTextAsync("Tomatoes, Back fence");
        await page.GetByLabel("How much").FillAsync("1.2");
        await page.GetByLabel("Kilograms").CheckAsync();
        await Expect(page.GetByLabel("Put it in Mise's pantry too")).ToBeCheckedAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved, and in Mise's pantry.");
        await Expect(page.Locator("main .fig")).ToHaveTextAsync("1.2 kg");
        using var api = await foyer.ApiAsync("parent");
        Assert.Contains((await api.GetFromJsonAsync<JsonNode>("/mise/v1/pantry-items", Ct))!["items"]!.AsArray(), i => (string)i!["name"]! == "Tomatoes" && (string)i["location"]! == "PANTRY_LOCATION_GARDEN");

        // And it's finished with.
        await page.GotoAsync(new Uri(foyer.Address, "/potager/garden").ToString());
        await Link(page, "Tomatoes").ClickAsync();
        await page.GetByLabel("Went well").CheckAsync();
        await Button(page, "Finish").ClickAsync();
        await Expect(Section(page, "Finished lately")).ToContainTextAsync("Tomatoes");
        Assert.Empty(problems);
    }

    /// <summary>Every page at a phone's and a desk's width: nothing runs off the side, and every control has its name. SHOTS names a folder to keep pictures in.</summary>
    [Fact]
    public async Task Every_page_fits()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        await api.GetAsync("/v1/assistants", Ct);
        var plants = (await api.GetFromJsonAsync<JsonNode>("/potager/v1/plants", Ct))!["plants"]!.AsArray().ToDictionary(p => (string)p!["name"]!, p => p!);
        string Plant(string name) => (string)plants[name]["id"]!;
        async Task<string> AddAsync(string path, object body)
        {
            using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, said);
            return (string?)JsonNode.Parse(said)!["id"] ?? "";
        }

        var fence = await AddAsync("beds", new { name = "Back fence", size = "2.4 by 1.2 m", sun = "SUN_FULL", waterEveryDays = 2, feedEveryWeeks = 2, note = "Compost dug in last month" });
        var pot = await AddAsync("beds", new { name = "Herb pot by the kitchen door", kind = "BED_KIND_POT", size = "40 cm", sun = "SUN_PART", waterEveryDays = 1 });
        var lemon = await AddAsync("beds", new { name = "Lemon tree", kind = "BED_KIND_TREE" });
        await AddAsync("beds", new { name = "Old bathtub", size = "1.5 m" });
        var area = await AddAsync("areas", new { name = "Garden", widthCm = 1000, lengthCm = 800, northDeg = 30 });
        await AddAsync($"beds/{fence}:place", new { widthCm = 240, lengthCm = 120, placement = new { xCm = 250, yCm = 200, turnDeg = 15 } });
        await AddAsync($"beds/{pot}:place", new { widthCm = 40, placement = new { xCm = 600, yCm = 250 } });
        await AddAsync($"beds/{lemon}:place", new { widthCm = 250, placement = new { xCm = 820, yCm = 180 } });
        await AddAsync("beds", new { name = "Strawberries", widthCm = 300, lengthCm = 90, placement = new { xCm = 780, yCm = 500 } });
        var boxes = new List<string>();
        foreach (var (_, _, _, body) in Boxes.Nine()) boxes.Add(await AddAsync("beds", body));
        var (box, small) = (boxes[0], boxes[3]);
        await AddAsync("plantings", new { plantId = Plant("Lettuce"), bedId = box, startedOn = Day(-30), patch = new { xCm = 0, yCm = 0, widthCm = 90, lengthCm = 87 } });
        foreach (var (at, name) in new[] { (3, "Basil"), (4, "Lettuce"), (6, "Basil") }) await AddAsync("plantings", new { plantId = Plant(name), bedId = boxes[at], startedOn = Day(-30), patch = new { xCm = 0, yCm = 0, widthCm = 47, lengthCm = 47 } });
        foreach (var (at, days) in new[] { (0, 9), (1, 2), (3, 12), (4, 3), (5, 1) }) await AddAsync($"beds/{boxes[at]}:fill", new { filledAt = DateTimeOffset.UtcNow.AddDays(-days).ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
        var tomatoes = await AddAsync("plantings", new { plantId = Plant("Tomatoes"), bedId = fence, startedOn = Day(-92), note = "Two cherry, one beefsteak", patch = new { xCm = 0, yCm = 0, widthCm = 120, lengthCm = 120 } });
        await AddAsync("plantings", new { plantId = Plant("Beans"), bedId = fence, startedOn = Day(-55), patch = new { xCm = 110, yCm = 0, widthCm = 60, lengthCm = 120 }, layout = "LAYOUT_ROWS" });
        await AddAsync("plantings", new { plantId = Plant("Basil"), bedId = pot, startedOn = Day(-20) });
        var done = await AddAsync("plantings", new { plantId = Plant("Snow peas"), bedId = fence, startedOn = Day(-170) });
        var trellis = await AddAsync("supports", new { kind = "SUPPORT_KIND_TRELLIS", bedId = fence, along = "EDGE_NORTH", heightCm = 180, note = "Wire on two posts" });
        var side = await AddAsync("supports", new { kind = "SUPPORT_KIND_FENCE", x1Cm = 30, y1Cm = 400, x2Cm = 420, y2Cm = 400, heightCm = 170, blocksSun = true, name = "Side fence" });
        await AddAsync("supports", new { kind = "SUPPORT_KIND_STAKES", x1Cm = 560, y1Cm = 420, x2Cm = 560, y2Cm = 420, heightCm = 200 });
        await AddAsync("plantings", new { plantId = Plant("Cucumbers"), bedId = fence, startedOn = Day(-20), supportId = trellis });
        await AddAsync($"plantings/{done}:finish", new { finishedOn = Day(-60), outcome = "OUTCOME_WELL" });
        var corn = plants["Sweet corn"].AsObject();
        corn["chosen"] = true;
        (await api.PutAsJsonAsync("/potager/v1/plants/" + Plant("Sweet corn"), corn, Ct)).EnsureSuccessStatusCode();
        await AddAsync("harvests", new { harvest = new { plantingId = done, pickedOn = Day(-9), amount = 1.25, unit = "HARVEST_UNIT_KILOGRAM" } });
        await AddAsync("harvests", new { harvest = new { plantId = Plant("Basil"), pickedOn = Day(-3), amount = 2, unit = "HARVEST_UNIT_BUNCH", note = "For pesto" }, putInPantry = true });
        await AddAsync("harvests", new { harvest = new { plantId = Plant("Zucchini"), pickedOn = Day(0), amount = 3, unit = "HARVEST_UNIT_EACH" } });

        using var added = await api.PostAsJsonAsync("/potager/v1/seed-packets:add", new { packets = new object[] { new { plantName = "Beans", variety = "Blue Lake", packedOn = Day(-400), keptIn = "Shed tin" }, new { plantName = "Sweet corn", packedOn = Day(-1200) }, new { plantName = "Basil", left = "SEED_LEFT_NONE" } } }, Ct);
        var packet = (string)JsonNode.Parse(await added.Content.ReadAsStringAsync(Ct))!["packets"]![0]!["id"]!;
        await WeatherAsync(foyer, api);
        await using (var data = Npgsql.NpgsqlDataSource.Create(foyer.Database))
        await using (var before = data.CreateCommand("UPDATE potager.plants SET days_from = 60, days_to = 90, spacing_from_cm = 20, spacing_to_cm = 25, old_days = true, old_spacing = true WHERE key IN ('beans', 'mint', 'pumpkins')")) await before.ExecuteNonQueryAsync(Ct);
        string[] paths = ["", "weather", "potager/garden", "potager/jobs", "potager/plants", "potager/harvests", "potager/beds/new", $"potager/beds/{pot}/edit", "potager/beds/" + fence, "potager/beds/" + box, "potager/beds/" + small, "potager/garden/edit?add=box", "potager/garden/edit?bed=" + small, $"potager/plantings/new?bed={fence}&x=200&y=60", "potager/garden/setup", "potager/garden/edit", "potager/garden/edit?bed=" + fence, "potager/garden/edit?add=bed", "potager/plantings/new", "potager/plantings/" + tomatoes, "potager/plants/" + Plant("Tomatoes"), "potager/harvests/new?planting=" + tomatoes, "potager/seeds", "potager/seeds/new", "potager/seeds/" + packet, "settings", "potager/plants/months", "potager/plants/figures", "potager/supports/new?area=" + area, "potager/supports/new?bed=" + fence, "potager/supports/" + trellis, "potager/supports/" + side, "potager/garden?shade=midwinter", "potager/spray", "potager/spray/products/new"];
        var shots = Environment.GetEnvironmentVariable("SHOTS");
        foreach (var (width, height, scheme) in new[] { (390, 844, ColorScheme.Light), (390, 844, ColorScheme.Dark), (1280, 900, ColorScheme.Light), (1280, 900, ColorScheme.Dark) })
        {
            var page = await SignInAsync(foyer, "alex", new() { ColorScheme = scheme, Locale = "en-AU", ViewportSize = new() { Width = width, Height = height } });
            foreach (var (n, path) in paths.Index())
            {
                await page.GotoAsync(new Uri(foyer.Address, "/" + path).ToString());
                await Expect(page.Locator("h1").First).ToBeVisibleAsync();
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"/{path} runs off the side at {width}");
                Assert.Empty(await page.EvaluateAsync<string[]>("[...document.querySelectorAll('main input:not([type=hidden]), main select')].filter(e => !e.labels?.length && !e.ariaLabel && !e.hasAttribute('aria-labelledby')).map(e => e.name)"));
                if (path.StartsWith("potager/", StringComparison.Ordinal)) Assert.Empty(await page.EvaluateAsync<string[]>(RunTogether));
                if (shots is null) continue;
                // The page scrolls inside the shell, so a picture of all of it needs a window that tall.
                var tall = await page.EvaluateAsync<int>("Math.max(...[...document.querySelectorAll('*')].map(e => e.scrollHeight))");
                if (!path.Contains("garden/edit", StringComparison.Ordinal)) await page.SetViewportSizeAsync(width, Math.Clamp(tall + 160, height, 3500));
                await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                await File.WriteAllBytesAsync(Path.Combine(shots, $"{n:00}-{Ids().Replace(path.Length == 0 ? "home" : path, "-id").Replace('/', '-').Replace('?', '-')}-{width}-{scheme}.png".ToLowerInvariant()), await page.ScreenshotAsync(new() { FullPage = true }), Ct);
                await page.SetViewportSizeAsync(width, height);
            }

            await page.Context.CloseAsync();
        }
    }

    /// <summary>In a row or a tick, a name or a small line that starts before the one above it has ended.</summary>
    private const string RunTogether = """
        [...document.querySelectorAll('main .li>.grow, main .pick>.grow')].flatMap(row => {
            const lines = [...row.querySelectorAll(':scope>strong, :scope>small')].filter(e => e.offsetHeight);
            return lines.slice(1).filter((e, i) => e.getBoundingClientRect().top < lines[i].getBoundingClientRect().bottom - 1).map(e => row.textContent.trim());
        })
        """;

    /// <summary>The weather of an invented house with a Home Assistant: warm, dry and windy in the afternoons, with a shower in three days.</summary>
    private static async Task WeatherAsync(Arrangement foyer, HttpClient api)
    {
        var (says, now) = (foyer.Outside.HouseSays, DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600 * 3600));
        var weather = new { entity_id = "weather.home", state = "sunny", last_changed = now, attributes = new { friendly_name = "Our forecast", temperature_unit = "°C", wind_speed_unit = "km/h", precipitation_unit = "mm", supported_features = 3, attribution = "Weather by Someone" } };
        // A day's height is at 2 pm, which is 4 am UTC where home is.
        double Sun(int h) => Math.Cos((now.AddHours(h).Hour - 4) / 12.0 * Math.PI);
        says["/api/config"] = """{"location_name":"Our place","version":"2026.12.1","latitude":-30.05123,"longitude":150.04444,"elevation":412}""";
        says["/api/states"] = JsonSerializer.Serialize(new[] { weather });
        says["/api/states/weather.home"] = JsonSerializer.Serialize(weather);
        object Of(object forecast) => new { service_response = new Dictionary<string, object> { ["weather.home"] = new { forecast } } };
        says["/api/services/weather/get_forecasts hourly"] = JsonSerializer.Serialize(Of(Enumerable.Range(0, 120).Select(h => new { datetime = now.AddHours(h), temperature = Math.Round(23 + (7 * Sun(h)), 1), humidity = Math.Round(60 - (25 * Sun(h))), wind_speed = Math.Round(12 + (8 * Sun(h))), wind_gust_speed = Math.Round(20 + (13 * Sun(h))), precipitation = h is > 70 and < 74 ? 2.4 : 0, precipitation_probability = h is > 66 and < 78 ? 70 : 5 })));
        says["/api/services/weather/get_forecasts daily"] = JsonSerializer.Serialize(Of(Enumerable.Range(0, 7).Select(d => new { datetime = now.AddDays(d), temperature = 30 + (d % 3), templow = 16 - (d % 2), precipitation = d == 3 ? 7.2 : 0, precipitation_probability = d == 3 ? 70 : 5 })));
        foreach (var (path, body) in new (string, object)[]
        {
            ("connections/home-assistant", new { address = "http://192.168.1.20:8123", token = Outside.HouseToken }),
            ("weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }),
            ("weather/source", new { kind = "WEATHER_SOURCE_KIND_HOME_ASSISTANT", weather = "weather.home" }),
        })
        {
            using var answer = await api.PutAsJsonAsync("/v1/" + path, body, Ct);
            Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }

        // Foyer's own round fetches it, every ten seconds.
        for (var i = 0; i < 60 && (await api.GetFromJsonAsync<JsonNode>("/v1/weather", Ct))!["hours"]?.AsArray() is not { Count: > 0 }; i++) await Task.Delay(500, Ct);
        Assert.NotEmpty((await api.GetFromJsonAsync<JsonNode>("/v1/weather", Ct))!["hours"]!.AsArray());
    }

    [GeneratedRegex("/?=?[0-9a-f]{8}-[0-9a-f-]{27}")]
    private static partial Regex Ids();
}
