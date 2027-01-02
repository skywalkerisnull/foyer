using Foyer.Host.Infrastructure;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>Running Foyer, as whoever runs it meets it, and what anybody sees who asked for too much at once (ADR-0019, steps 5 and 7).</summary>
public class RunningJourneyTests(Services services, Browser browser)
{
    private const string Rate = "home.rate_requests", Seats = "alpha.seats";

    /// <param name="givesBack">False where too much is asked for on purpose: otherwise some are given back each second, and a slow machine never gets there.</param>
    private Task<Arrangement> StartAsync(bool givesBack = true) => Arrangement.StartAsync(services, split: false, ["alpha"], () => [new Alpha()],
        givesBack ? null : s => s.AddSingleton(of => ActivatorUtilities.CreateInstance<RequestLimits>(of, false)), "--Foyer:RunBy=alex", "--Home:RateRequests=600");

    /// <summary>From an address outside, as nobody on this machine is counted.</summary>
    private async Task<IPage> SignInAsync(Arrangement foyer, bool script = true, int width = 390, ColorScheme scheme = ColorScheme.Light)
    {
        var context = await browser.Chromium.NewContextAsync(new()
        {
            JavaScriptEnabled = script, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 844 }, ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Forwarded-For"] = "203.0.113.7" },
        });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#me")).ToBeVisibleAsync();
        return page;
    }

    private static ILocator Of(IPage page, string id) => page.Locator($"[id='{id}']");

    private static async Task SayAsync(IPage page, Arrangement foyer, string id, string value, string? most = null)
    {
        await page.GotoAsync($"{foyer.Address}running?at={id}");
        if (!await Of(page, id).EvaluateAsync<bool>("e => e.open")) await Of(page, id).Locator("summary").ClickAsync();
        await Of(page, id + "-value").FillAsync(value);
        if (most is not null) await Of(page, id).Locator("input[name=most]").FillAsync(most);
        await Of(page, id + "-save").ClickAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_limit_is_set_a_slip_is_refused_and_a_trial_is_kept(bool script)
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, script);
        // A value typed without the tick is told of, not dropped.
        await SayAsync(page, foyer, Seats, "5");
        var why = Of(page, Seats + "-wrong");
        await Expect(why).ToContainTextAsync("Nothing was changed.");
        await Expect(why).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(Of(page, Seats + "-value")).ToBeInViewportAsync(new() { Ratio = 1 });
        if (script) await Expect(why).ToBeFocusedAsync();
        await SayAsync(page, foyer, Seats, "4", most: "8");
        await Expect(Of(page, Seats).GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved.");
        await Expect(Of(page, Seats)).ToContainTextAsync("Here: at most 8.");

        await SayAsync(page, foyer, Rate, "900");
        await Expect(Of(page, Rate)).ToContainTextAsync("Being tried until");
        // Only what's between the bars moves: the page itself has nowhere to go, or the bar at the top would be gone for good.
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollHeight <= innerHeight"));
        // Not before it's in use everywhere, and then from a page loaded since.
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        await page.GotoAsync(foyer.Address + "running");
        await Of(page, Rate + "-keep").ClickAsync();
        await Expect(Of(page, Rate).GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved.");
        await Expect(Of(page, Rate)).Not.ToContainTextAsync("Being tried");
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
    }

    [Fact]
    public async Task Too_much_at_once_has_a_way_on()
    {
        await using var foyer = await StartAsync(givesBack: false);
        var page = await SignInAsync(foyer);
        await RefusedAsync(page, foyer);
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Try again" })).ToHaveAttributeAsync("href", "/running");
    }

    private static async Task RefusedAsync(IPage page, Arrangement foyer)
    {
        var refused = page.GetByRole(AriaRole.Heading, new() { Name = "Too much at once" });
        // Until there are none left, however long it takes. Where some are given back (the pictures), there may be one again by when the page is asked for.
        for (var times = 0; times < 10 && await refused.CountAsync() == 0; times++)
        {
            await page.EvaluateAsync("async () => { for (let i = 0; i < 100; i++) if ((await Promise.all(Array.from({ length: 50 }, () => fetch('/attention/count').then(r => r.status)))).includes(429)) return; }");
            await page.GotoAsync(foyer.Address + "running");
        }

        await Expect(refused).ToBeVisibleAsync();
    }

    /// <summary>With FOYER_SHOTS set to a folder, the pages are put there to look at, by phone and computer, light and dark: with a trial running, one row open, a slip refused, and too much at once.</summary>
    [Fact]
    public async Task What_running_foyer_looks_like()
    {
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
        await using var foyer = await StartAsync();
        var first = await SignInAsync(foyer);
        await SayAsync(first, foyer, Seats, "4", most: "8");
        await Expect(Of(first, Seats)).ToContainTextAsync("Here: at most 8.");
        await SayAsync(first, foyer, Rate, "900");
        await Expect(Of(first, Rate)).ToContainTextAsync("Being tried until");
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            var page = await SignInAsync(foyer, width: width, scheme: scheme);
            async Task PictureAsync(string name, bool whole = true)
            {
                await page.EvaluateAsync("document.fonts.ready");
                // Not while one page fades into the next.
                await page.EvaluateAsync("async () => { do { await new Promise(r => setTimeout(r, 100)); await Promise.allSettled(document.getAnimations().map(a => a.finished)); } while (document.getAnimations().some(a => a.playState === 'running')); }");
                if (whole) await page.SetViewportSizeAsync(width, await page.EvaluateAsync<int>("() => { const m = document.querySelector('main'); return m.scrollHeight + innerHeight - m.clientHeight; }"));
                await page.ScreenshotAsync(new() { Path = $"{folder}/running-{name}-{width}{scheme}.png" });
                await page.SetViewportSizeAsync(width, 844);
            }

            await page.GotoAsync($"{foyer.Address}running?at={Seats}");
            await Of(page, Seats).Locator("summary").ClickAsync();
            await PictureAsync("trial");
            await page.GotoAsync(foyer.Address + "running?show=changed");
            await PictureAsync("said");
            await page.GotoAsync(foyer.Address + "running/changes");
            await PictureAsync("changes");
            await SayAsync(page, foyer, Seats, "5");
            await Expect(Of(page, Seats + "-wrong")).ToContainTextAsync("Nothing was changed.");
            await PictureAsync("slip", whole: false);
        }

        // Last, as they're all alex.
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            await first.SetViewportSizeAsync(width, 844);
            await first.EmulateMediaAsync(new() { ColorScheme = scheme });
            if (width == 390 && scheme == ColorScheme.Light) await RefusedAsync(first, foyer);
            await first.ScreenshotAsync(new() { Path = $"{folder}/running-toomuch-{width}{scheme}.png" });
        }
    }
}
