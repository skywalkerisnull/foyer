using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>ADR-0027: say where to and when, look at what will change, change it over, and take it back.</summary>
public sealed class MovingJourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task HomeAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.0, longitude = 150.0, town = "Gullhaven, Queensland" }, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task SayAsync(IPage page)
    {
        await Expect(page.GetByText("Somewhere that isn’t in the list")).ToBeVisibleAsync();
        await page.GetByLabel("Town", new() { Exact = true }).Last.FillAsync("Fernmere, Queensland");
        await page.GetByLabel("Latitude").FillAsync("-27");
        await page.GetByLabel("Longitude").FillAsync("153");
        await page.GetByLabel("When?").FillAsync(DateTime.UtcNow.AddDays(50).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Planned_looked_at_changed_over_and_taken_back(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await HomeAsync(foyer);
        var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script);
        await page.GotoAsync(foyer.Address + "setup");
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Get ready, then change over") }).ClickAsync();
        // One in another time zone is shown, says why, and can't be chosen.
        await page.GetByLabel("Town", new() { Exact = true }).FillAsync("Perth");
        await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();
        await Expect(page.GetByLabel("Perth, Western Australia")).ToBeDisabledAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "It isn’t in the list" }).ClickAsync();
        await SayAsync(page);
        // The other home's name is no name for this one, and nothing typed is lost by saying so.
        await page.GetByLabel("What will you call it?").FillAsync("Gullhaven");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("Give this one another name")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Latitude")).ToHaveValueAsync("-27");
        await page.GetByLabel("What will you call it?").FillAsync("");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("Nothing else changes until you say you’ve moved")).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "See what will change" }).ClickAsync();
        await Expect(page.Locator(".lead")).ToHaveTextAsync("Gullhaven to Fernmere. Nothing has changed yet.");
        await page.GetByRole(AriaRole.Button, new() { Name = "We’ve moved: change it all" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Welcome to Fernmere");
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Gullhaven") }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Gullhaven");
        await page.GetByRole(AriaRole.Link, new() { Name = "Moving home", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "We haven’t moved: take it back" }).ClickAsync();
        await Expect(page.GetByText("Home is Gullhaven again")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Not moving after all" }).ClickAsync();
        await Expect(page.GetByText("You’re not moving. Nothing was changed.")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Its_pages_fit_a_phone_and_a_computer()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await HomeAsync(foyer);
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (320, ColorScheme.Light), (1440, ColorScheme.Light), (1440, ColorScheme.Dark) })
        {
            var page = await SetupJourneyTests.SignedInAsync(browser, foyer, scheme: scheme, width: width);
            async Task SeeAsync(string name)
            {
                await SetupJourneyTests.FitsAsync(page);
                await SetupJourneyTests.ShotAsync(page, $"{name}-moving-{width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
            }

            await page.GotoAsync(foyer.Address + "moving");
            await page.GetByLabel("Town", new() { Exact = true }).FillAsync("Port");
            await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();
            await Expect(page.GetByText("Which one?")).ToBeVisibleAsync();
            await SeeAsync("find");
            await page.GotoAsync(foyer.Address + "moving?typed=1");
            await SayAsync(page);
            await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Expect(page.GetByText("Nothing else changes")).ToBeVisibleAsync();
            await SeeAsync("coming");
            await page.GotoAsync(foyer.Address + "moving/preview");
            await SeeAsync("preview");
            await page.GetByRole(AriaRole.Button, new() { Name = "We’ve moved: change it all" }).ClickAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("Welcome to Fernmere");
            await SeeAsync("moved");
            await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Gullhaven") }).ClickAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("Gullhaven");
            await SeeAsync("lived");
            await page.GotoAsync(foyer.Address + "moving");
            await page.GetByRole(AriaRole.Button, new() { Name = "We haven’t moved: take it back" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Not moving after all" }).ClickAsync();
            await Expect(page.GetByText("You’re not moving")).ToBeVisibleAsync();
            await page.Context.CloseAsync();
        }
    }
}
