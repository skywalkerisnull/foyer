using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>The hose in one hand and the phone in the other.</summary>
public class WickingJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> AddAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, said);
        return JsonNode.Parse(said)!;
    }

    private async Task<(Arrangement Foyer, HttpClient Api, IPage Page, string Box)> StartAsync(bool script = true)
    {
        var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        foyer.Weather.Rain = 0;
        var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        (await api.PostAsJsonAsync("/potager/v1/areas", new { name = "Garden", widthCm = 900, lengthCm = 700 }, Ct)).EnsureSuccessStatusCode();
        var box = (string)(await AddAsync(api, "beds", new { name = "Box 1", kind = "BED_KIND_RAISED", reservoirLitres = 60, widthCm = 200, lengthCm = 100, placement = new { xCm = 300, yCm = 300 } }))["id"]!;
        await AddAsync(api, $"beds/{box}:fill", new { filledAt = DateTimeOffset.UtcNow.AddDays(-30).ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("child-robin");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return (foyer, api, page, box);
    }

    private static async Task<int> FillsAsync(HttpClient api, string box) => (await api.GetFromJsonAsync<JsonNode>($"/potager/v1/beds/{box}/fills", Ct))!["fills"]!.AsArray().Count;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Filled_from_the_map_in_two_taps(bool script)
    {
        var (foyer, api, page, box) = await StartAsync(script);
        await using var _ = foyer;
        using var __ = api;
        await page.GotoAsync(new Uri(foyer.Address, "/potager/garden").ToString());
        await Expect(page.Locator(".map .gauge")).ToHaveCountAsync(1);
        await page.Locator(".map a.its").TapAsync();
        await Expect(page.Locator("#water")).ToContainTextAsync("Probably empty");
        await page.GetByRole(AriaRole.Button, new() { Name = "Filled Box 1. It was: Empty" }).TapAsync();
        await Expect(page.Locator("#water")).ToContainTextAsync("About full");
        await Expect(page.Locator("#water")).ToContainTextAsync("Filled today by");
        Assert.Equal(2, await FillsAsync(api, box));
    }

    [Fact]
    public async Task Filled_with_no_connection_it_waits_and_is_sent_once()
    {
        var (foyer, api, page, box) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await page.GotoAsync(new Uri(foyer.Address, "/potager/beds/" + box).ToString());
        await page.Context.SetOfflineAsync(true);
        await page.EvaluateAsync("window.dispatchEvent(new Event('offline'))");
        await page.GetByRole(AriaRole.Button, new() { Name = "Filled Box 1. It was: About half" }).TapAsync();
        await Expect(page.Locator("#water")).ToContainTextAsync("Filled, waiting to send");
        await Expect(page.Locator("#water form[action$='/fill']")).ToHaveCountAsync(0);
        Assert.Equal(1, await FillsAsync(api, box));
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        for (var i = 0; i < 100 && await FillsAsync(api, box) < 2; i++) await Task.Delay(100, Ct);
        var fills = (await api.GetFromJsonAsync<JsonNode>($"/potager/v1/beds/{box}/fills", Ct))!["fills"]!.AsArray();
        Assert.Equal((2, "FOUND_ABOUT_HALF"), (fills.Count, (string)fills[0]!["found"]!));
    }
}
