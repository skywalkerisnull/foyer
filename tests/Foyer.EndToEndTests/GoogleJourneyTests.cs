using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>
/// Google Calendar connected from Connections, shown on the calendar and taken away, with and without script. The browser never goes to Google: it's sent to a stand-in of another
/// origin instead, so that the redirect after the form, the service worker and the content policy are all as they'd be. With FOYER_SHOTS set to a folder, pictures at 390 and
/// 1440 px, light and dark.
/// </summary>
public class GoogleJourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Where someone agrees, as Google has it: a page of its own, which sends them back.</summary>
    private static async Task<WebApplication> ConsentAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapGet("/auth", (string redirect_uri, string state) => Results.Content(
            $"<!DOCTYPE html><title>Stand-in</title><a href=\"{System.Net.WebUtility.HtmlEncode($"{redirect_uri}?code=made-up&state={Uri.EscapeDataString(state)}")}\">Allow</a>", "text/html"));
        await app.StartAsync(Ct);
        return app;
    }

    private sealed record Journey(Arrangement Foyer, IPage Page, WebApplication Consent) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Page.Context.CloseAsync();
            await Foyer.DisposeAsync();
            await Consent.DisposeAsync();
        }

        /// <summary>From the Connections page to the stand-in, yes there, and back.</summary>
        public async Task ConnectAsync()
        {
            await Page.GetByRole(AriaRole.Button, new() { Name = "Connect Google Calendar" }).ClickAsync();
            await Page.GetByRole(AriaRole.Link, new() { Name = "Allow" }).ClickAsync();
            await Expect(Page.GetByText("Google Calendar is connected.")).ToBeVisibleAsync();
        }
    }

    private async Task<Journey> StartAsync(BrowserNewContextOptions options)
    {
        var consent = await ConsentAsync();
        var foyer = await Arrangement.StartAsync(services, false, null, [.. Arrangement.WithGoogle, $"--Google:Authorize={consent.Urls.First()}/auth"]);
        var tomorrow = DateTime.UtcNow.AddHours(10).AddDays(1).ToString("yyyy-MM-dd");
        foyer.Outside.Google.Add(("/events?", $$$"""{"items":[{"summary":"Swimming","start":{"dateTime":"{{{tomorrow}}}T09:00:00+10:00"},"end":{"dateTime":"{{{tomorrow}}}T10:00:00+10:00"}}]}"""));
        options.TimezoneId = "Australia/Brisbane";
        var context = await browser.Chromium.NewContextAsync(options);
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        // As a phone has it: the post and what follows go through the worker.
        if (options.JavaScriptEnabled != false) await page.EvaluateAsync("navigator.serviceWorker.ready.then(() => navigator.serviceWorker.controller || new Promise(on => navigator.serviceWorker.addEventListener('controllerchange', on, { once: true })))");
        return new(foyer, page, consent);
    }

    [Theory]
    [InlineData(true, 390)]
    [InlineData(false, 390)]
    [InlineData(true, 1440)]
    [InlineData(false, 1440)]
    public async Task Connected_shown_and_taken_away(bool script, int width)
    {
        await using var journey = await StartAsync(new() { JavaScriptEnabled = script, HasTouch = width == 390, ViewportSize = new() { Width = width, Height = 900 } });
        var (foyer, page, _) = journey;
        await page.GotoAsync(foyer.Address + "connections");
        await journey.ConnectAsync();
        // Straight to the choice, with it ready.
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
                await using var journey = await StartAsync(new() { HasTouch = width == 390, ViewportSize = new() { Width = width, Height = 900 }, ColorScheme = scheme });
                var (foyer, page, _) = journey;
                var name = $"{width}-{scheme.ToString().ToLowerInvariant()}.png";
                async Task TakeAsync(string what)
                {
                    await page.EvaluateAsync("document.fonts.ready");
                    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{what}-{name}") });
                }

                await page.GotoAsync(foyer.Address + "connections");
                await TakeAsync("connections");
                await journey.ConnectAsync();
                await TakeAsync("your-calendars");
                await page.GotoAsync(foyer.Address + "calendar?view=list");
                await TakeAsync("calendar-busy");
                await page.GotoAsync(foyer.Address + "calendar");
                await TakeAsync("calendar");
            }
        }
    }
}
