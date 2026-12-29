using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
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
        await Expect(page.Locator("#worked-out")).ToContainTextAsync("The label of Shed spray");
        if (!script) return;
        var shed = (string)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/spray-products", Ct))!["products"]![0]!["id"]!;
        await EachFitsAsync(foyer, context, "fine", "potager/spray", "potager/spray?for=" + shed, "potager/spray/products/" + shed);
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
        await Expect(page.Locator("#outlook h2")).ToContainTextAsync("Can't say: nobody has said");
        await context.SetOfflineAsync(true);
        await LeftAsync();
        await Expect(page.Locator("#outlook h2")).ToHaveTextAsync("Can't say: this was worked out earlier, and there's no connection.");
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
                await page.EvaluateAsync("document.querySelectorAll('details').forEach(d => d.open = true)");
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"/{path} runs off the side at {width}");
                if (shots is not null) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"spray-{called}-{width}-{scheme}-{n}.png") });
            }
        }
    }
}
