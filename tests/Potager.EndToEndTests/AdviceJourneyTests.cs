using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.EndToEndTests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>Asking the phone what can go in.</summary>
public class AdviceJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_months_are_changed_for_where_home_is_and_a_cold_night_is_said(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], null, "--Push:Enabled=false");
        foyer.Weather.Temperature = 1;
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        (await api.PostAsJsonAsync("/potager/v1/plants", new { name = "Melons", chosen = true, start = "START_DIRECT", frost = "FROST_TENDER", sowFrom = 1, sowTo = 12 }, Ct)).EnsureSuccessStatusCode();
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();

        await page.GotoAsync(new Uri(foyer.Address, "/potager/plants").ToString());
        var waiting = page.Locator("section").Filter(new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = "Best to wait" }) });
        await Expect(waiting.Locator(".li").Filter(new() { HasText = "Melons" })).ToContainTextAsync("rost");
        await page.GetByRole(AriaRole.Link, new() { Name = "See what would change" }).TapAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Months for where we are");
        await page.GetByLabel("Potatoes").UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Use these months" }).TapAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Plants", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText("One plant has the months for another climate.")).ToBeVisibleAsync();
        await page.Locator("a.li").Filter(new() { HasText = "Tomatoes" }).TapAsync();
        await Expect(page.GetByText("These months are for a warm temperate climate.")).ToBeVisibleAsync();
    }
}
