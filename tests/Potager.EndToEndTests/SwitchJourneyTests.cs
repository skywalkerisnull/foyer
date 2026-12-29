using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>Turning off what a home doesn't use of the garden, from Settings.</summary>
public class SwitchJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string Day(int fromToday) => DateTime.UtcNow.AddHours(10).AddDays(fromToday).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<string> AddAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, said);
        return (string?)JsonNode.Parse(said)!["id"] ?? "";
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Turned_off_its_gone_from_the_garden_and_what_was_sprayed_still_warns(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        using var api = await foyer.ApiAsync("parent");
        var tomatoes = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/plants", Ct))!["plants"]!.AsArray().First(p => (string)p!["name"]! == "Tomatoes")!["id"]!;
        var area = await AddAsync(api, "areas", new { name = "Back", widthCm = 900, lengthCm = 600 });
        // A bed says which area it's in once there are two.
        await AddAsync(api, "areas", new { name = "Front", widthCm = 400, lengthCm = 300 });
        var box = await AddAsync(api, "beds", new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 200, lengthCm = 100, reservoirLitres = 100, placement = new { areaId = area, xCm = 300, yCm = 200 } });
        var planting = await AddAsync(api, "plantings", new { plantId = tomatoes, bedId = box, startedOn = Day(-95), readyOn = Day(0) });
        var product = await AddAsync(api, "spray-products", new { name = "Shed spray", withholdingDays = 7 });
        await AddAsync(api, "sprays", new { spray = new { productId = product, bedIds = new[] { box } } });

        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        Task GoAsync(string path) => page.GotoAsync(new Uri(foyer.Address, path).ToString());
        await GoAsync("/");
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();

        async Task TurnOffAsync(string name, bool asks = false)
        {
            await GoAsync("/settings/at/potager." + name.Split(' ')[^1] switch { "boxes" => "wicking", "map" => "map", "bank" => "seeds", _ => "spraying" });
            var it = page.GetByRole(AriaRole.Switch, new() { Name = name, Exact = true });
            await it.ClickAsync();
            if (!script) await page.GetByRole(AriaRole.Button, new() { Name = "Save " + char.ToLowerInvariant(name[0]) + name[1..], Exact = true }).ClickAsync();
            if (asks)
            {
                await Expect(page.Locator("main")).ToContainTextAsync("Nothing will remind you to water Box 1: it has no days set. Watering is only in Jobs: no notification.");
                await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Set its days" })).ToHaveAttributeAsync("href", $"/potager/beds/{box}/edit");
                if (script) await PicturesAsync(foyer, context, "asks", page.Url);
                await page.GetByRole(AriaRole.Button, new() { Name = "Change it", Exact = true }).ClickAsync();
            }

            await Expect(it).Not.ToBeCheckedAsync();
        }

        await TurnOffAsync("Wicking boxes", asks: true);
        foreach (var name in new[] { "Spraying", "Garden map", "Seed bank" }) await TurnOffAsync(name);
        await Arrangement.SettleAsync();

        await GoAsync("/potager/garden");
        await Expect(page.Locator("#bed-" + box)).ToContainTextAsync("Back · Raised bed");
        await Expect(page.Locator("#bed-" + box)).ToContainTextAsync("No picking until");
        await Expect(page.Locator(".map, .gauge")).ToHaveCountAsync(0);
        await Expect(page.Locator("a[href='/potager/spray']")).ToHaveCountAsync(0);
        await GoAsync("/potager/plantings/" + planting);
        await page.GetByRole(AriaRole.Link, new() { Name = "What was sprayed" }).ClickAsync();
        await Expect(page.Locator("#no-picking")).ToContainTextAsync("Tomatoes");
        await Expect(page.Locator("#outlook")).ToHaveCountAsync(0);
        if (script) await PicturesAsync(foyer, context, "off", "/potager/garden", "/potager/spray", "/potager/plantings/" + planting, "/potager/beds/" + box, $"/potager/beds/{box}/edit", "/potager/plants", "/settings/apps/potager");
        // Recorded by mistake, it can still be taken out.
        await page.GetByRole(AriaRole.Link, new() { Name = "Remove Shed spray" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await GoAsync("/potager/plantings/" + planting);
        await Expect(page.Locator("main")).Not.ToContainTextAsync("No picking until");
    }

    /// <summary>On a phone and a desk, light and dark, nothing runs off the side. SHOTS names a folder to keep pictures in.</summary>
    private async Task PicturesAsync(Arrangement foyer, IBrowserContext signedIn, string called, params string[] paths)
    {
        var (state, shots) = (await signedIn.StorageStateAsync(), Environment.GetEnvironmentVariable("SHOTS"));
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            await using var context = await browser.Chromium.NewContextAsync(new() { StorageState = state, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 1000 } });
            var page = await context.NewPageAsync();
            foreach (var (n, path) in paths.Index())
            {
                await page.GotoAsync(new Uri(foyer.Address, path).ToString());
                await Expect(page.Locator("h1").First).ToBeVisibleAsync();
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"{path} runs off the side at {width}");
                if (shots is not null) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"switches-{called}-{width}-{scheme}-{n}.png"), FullPage = true });
            }
        }
    }
}
