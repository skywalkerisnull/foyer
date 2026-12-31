using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>
/// Google Calendar connected from Connections, shown on the calendar and taken away, with and without script. The browser never goes to Google: what Foyer would send it there with is
/// caught, and it's brought back as Google would. With FOYER_SHOTS set to a folder, pictures at 390 and 1440 px, light and dark.
/// </summary>
public class GoogleJourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(Arrangement Foyer, IPage Page)> StartAsync(BrowserNewContextOptions options)
    {
        var foyer = await Arrangement.StartAsync(services, false, null, Arrangement.WithGoogle);
        var tomorrow = DateTime.UtcNow.AddHours(10).AddDays(1).ToString("yyyy-MM-dd");
        foyer.Outside.Google.Add(("/events?", $$$"""{"items":[{"summary":"Swimming","start":{"dateTime":"{{{tomorrow}}}T09:00:00+10:00"},"end":{"dateTime":"{{{tomorrow}}}T10:00:00+10:00"}}]}"""));
        options.TimezoneId = "Australia/Brisbane";
        var context = await browser.Chromium.NewContextAsync(options);
        context.SetDefaultTimeout(10_000);
        await context.RouteAsync(url => new Uri(url).Host.EndsWith("google.com", StringComparison.Ordinal), route => route.AbortAsync());
        // A redirect that's followed can't be caught, so it's caught before it: Foyer's answer is taken and the way back given instead.
        await context.RouteAsync(url => new Uri(url).AbsolutePath == "/connections/google", async route =>
        {
            var answer = await route.FetchAsync(new() { MaxRedirects = 0 });
            var there = new Uri(answer.Headers["location"]);
            Assert.Equal("accounts.google.com", there.Host);
            var state = System.Web.HttpUtility.ParseQueryString(there.Query)["state"]!;
            await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = $"<meta http-equiv=\"refresh\" content=\"0;url=/connections/google/callback?code=made-up&amp;state={Uri.EscapeDataString(state)}\">" });
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return (foyer, page);
    }

    [Theory]
    [InlineData(true, 390)]
    [InlineData(false, 390)]
    [InlineData(true, 1440)]
    [InlineData(false, 1440)]
    public async Task Connected_shown_and_taken_away(bool script, int width)
    {
        var (foyer, page) = await StartAsync(new() { JavaScriptEnabled = script, HasTouch = width == 390, ViewportSize = new() { Width = width, Height = 900 } });
        await using var _ = foyer;
        await page.GotoAsync(foyer.Address + "connections");
        await page.GetByRole(AriaRole.Button, new() { Name = "Connect Google Calendar" }).ClickAsync();
        // Straight to the choice, with it ready.
        await Expect(page.GetByText("Google Calendar is connected.")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Calendar" })).ToBeFocusedAsync();

        // Left at busy, the calendar says why, and leads back to the choice.
        await page.GotoAsync(foyer.Address + "calendar?view=list");
        await page.GetByRole(AriaRole.Link, new() { Name = "Only you can change this: show what's on" }).First.ClickAsync();
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Calendar" }).SelectOptionAsync("Everything");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save Calendar" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Calendar" })).ToHaveValueAsync("3");
        await page.GotoAsync(foyer.Address + "calendar?view=list");
        await Expect(page.GetByText("Swimming").First).ToBeVisibleAsync();

        await page.GotoAsync(foyer.Address + "connections");
        await page.GetByRole(AriaRole.Button, new() { Name = "Disconnect Google Calendar" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Connect Google Calendar" })).ToBeVisibleAsync();
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Pictures()
    {
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        foreach (var width in new[] { 390, 1440 })
        {
            foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
            {
                var (foyer, page) = await StartAsync(new() { HasTouch = width == 390, ViewportSize = new() { Width = width, Height = 900 }, ColorScheme = scheme });
                await using var _ = foyer;
                var name = $"{width}-{scheme.ToString().ToLowerInvariant()}.png";
                async Task TakeAsync(string what)
                {
                    await page.EvaluateAsync("document.fonts.ready");
                    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{what}-{name}") });
                }

                await page.GotoAsync(foyer.Address + "connections");
                await TakeAsync("connections");
                await page.GetByRole(AriaRole.Button, new() { Name = "Connect Google Calendar" }).ClickAsync();
                await Expect(page.GetByText("Google Calendar is connected.")).ToBeVisibleAsync();
                await TakeAsync("your-calendars");
                await page.GotoAsync(foyer.Address + "calendar?view=list");
                await TakeAsync("calendar-busy");
                await page.GotoAsync(foyer.Address + "calendar");
                await TakeAsync("calendar");
                await page.Context.CloseAsync();
            }
        }
    }
}
