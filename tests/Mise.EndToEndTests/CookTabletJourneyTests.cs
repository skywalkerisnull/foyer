using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Cook mode on a tablet on the bench (ADR-0014): the step, what's next and the timers in view together, big things to press, and the whole cook
/// along the bottom. MISE_SHOTS keeps a picture of each size.</summary>
[Collection(E2eCollection.Name)]
public class CookTabletJourneyTests(E2eFixture fixture)
{
    /// <summary>Four steps, the first and third timed, started now by Aubrey. Returns the session's address.</summary>
    private async Task<string> StartAsync()
    {
        var page = await fixture.SignInAsync("aubrey");
        var title = $"Tablet cook {Guid.NewGuid().ToString("N")[..6]}";
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "4");
        await page.FillAsync("#ingredients", "2 onions\n2 tbsp olive oil\n700 g passata\n1 cup beef stock\n400 g spaghetti");
        await StepsUi.FillAsync(page, "Soften the onions in the olive oil.", "Stir in the passata and the beef stock.", "Simmer the sauce.", "Cook the spaghetti.");
        // Each sheet is shut again: open, it lies over the steps below it.
        await StepsUi.SetMinutesAsync(page, 1, 8);
        await StepsUi.SetMinutesAsync(page, 3, 45);
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        var id = new Uri(page.Url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[2];
        await page.Context.CloseAsync();

        var starter = await fixture.SignInAsync("aubrey", javaScript: false);
        await starter.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/prep?when=now&start=1");
        await starter.Locator(".start-confirm").GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).ClickAsync();
        await starter.WaitForURLAsync(u => new Uri(u).AbsolutePath.StartsWith("/mise/cook/sessions/", StringComparison.Ordinal));
        var session = new Uri(starter.Url).AbsolutePath;
        await starter.Context.CloseAsync();
        return session;
    }

    private async Task<IPage> OpenAsync(string session, int width, int height, bool javaScript = true, ColorScheme scheme = ColorScheme.Light)
    {
        var page = await fixture.SignInAsync("aubrey", javaScript: javaScript, width: width, height: height, colorScheme: scheme);
        await page.GotoAsync(fixture.BaseUrl + session + "?step=1");
        return page;
    }

    private static Task<bool> SidewaysAsync(IPage page) => page.EvaluateAsync<bool>(
        "() => [document.documentElement, ...document.querySelectorAll('#main, .cook-board, .cook-board__col, .cook-board__ticks')].some(e => e.scrollWidth > e.clientWidth + 1)");

    /// <summary>Where it is. Asked again when there's nothing: the board may be swapped in just then.</summary>
    internal static async Task<LocatorBoundingBoxResult> BoxAsync(ILocator at)
    {
        for (var tries = 0; tries < 20; tries++)
        {
            await Expect(at).ToBeVisibleAsync();
            if (await at.BoundingBoxAsync() is { } box) return box;
        }

        throw new InvalidOperationException($"{at} isn't shown.");
    }

    /// <summary>All of it inside the screen, and what's at its middle is it, not something over it. One a redraw has just replaced is nowhere: the new one is looked at.</summary>
    private static async Task AssertInViewAsync(ILocator at)
    {
        bool? seen = null;
        for (var tries = 0; seen is null && tries < 20; tries++)
        {
            seen = await at.EvaluateAsync<bool?>(@"e => {
                if (!e.isConnected) return null;
                const b = e.getBoundingClientRect(), top = document.elementFromPoint(b.x + b.width / 2, b.y + b.height / 2);
                const bottom = document.elementFromPoint(b.x + b.width / 2, b.bottom - 3);
                return b.top >= 0 && b.left >= 0 && b.bottom <= innerHeight && b.right <= innerWidth && [top, bottom].every(h => h && (e.contains(h) || h.contains(e)));
            }");
        }

        Assert.True(seen == true, $"{at} isn't all in view.");
    }

    [Theory]
    [InlineData(1180, 820, ColorScheme.Light)]
    [InlineData(1180, 820, ColorScheme.Dark)]
    [InlineData(820, 1180, ColorScheme.Light)]
    [InlineData(820, 1180, ColorScheme.Dark)]
    [InlineData(768, 1024, ColorScheme.Light)]
    [InlineData(1440, 900, ColorScheme.Light)]
    public async Task The_step_whats_next_and_a_running_timer_are_in_view_together(int width, int height, ColorScheme scheme)
    {
        var page = await OpenAsync(await StartAsync(), width, height, scheme: scheme);
        await Expect(page.Locator(".cook-phone")).ToBeHiddenAsync();
        await page.ClickAsync("#d-timer-1");
        await page.ClickAsync("#d-next");
        await Expect(page.Locator("#d-step-h")).ToHaveTextAsync("Step 2 of 4");

        var ring = page.Locator(".cook-rings .timer--ring");
        await Expect(ring).ToContainTextAsync("Soften the onions");
        await Expect(page.Locator(".cook-upnext")).ToContainTextAsync("Simmer the sauce.");
        foreach (var what in new[] { ".cook-current__text", ".cook-upnext", ".cook-rings .ring", ".cook-strip", "#d-prev", "#d-next", "#d-all-steps", "#d-screen-on" })
        {
            if (what != "#d-screen-on" || await page.Locator(what).IsVisibleAsync()) await AssertInViewAsync(page.Locator(what));
        }

        // The screen itself never scrolls; upright, a long step goes by behind the timers.
        Assert.False(await SidewaysAsync(page));
        foreach (var press in new[] { "#d-prev", "#d-next", ".cook-rings .timer__actions button", ".cook-board__ticks button >> nth=0", "#d-add-timer" })
        {
            var box = await BoxAsync(page.Locator(press));
            Assert.True(box.Height >= 60 && box.Width >= 60, $"{press} is {box.Width} by {box.Height}.");
        }

        var (previous, next) = (await BoxAsync(page.Locator("#d-prev")), await BoxAsync(page.Locator("#d-next")));
        Assert.InRange(previous.X, 0, 24);
        Assert.InRange(width - next.X - next.Width, 0, 24);
        Assert.InRange(height - next.Y - next.Height, 0, 24);

        // Side by side on its side, one under another upright.
        var (step, up) = (await BoxAsync(page.Locator(".cook-current")), await BoxAsync(page.Locator(".cook-upnext")));
        if (width >= 900) Assert.True(up.X >= step.X + step.Width); else Assert.True(up.Y >= step.Y + step.Height);

        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots)
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"tablet-{width}x{height}-{(scheme == ColorScheme.Dark ? "dark" : "light")}.png") });
    }

    [Theory]
    [InlineData(390, 844)]
    [InlineData(320, 640)]
    [InlineData(844, 390)]
    public async Task A_phone_keeps_its_own_screens_on_its_side_too(int width, int height)
    {
        var page = await OpenAsync(await StartAsync(), width, height);
        await Expect(page.Locator(".cook-phone")).ToBeVisibleAsync();
        await Expect(page.Locator("nav.cook-nav #next")).ToBeVisibleAsync();
        await Expect(page.Locator(".cook-desk")).ToBeHiddenAsync();
        Assert.False(await SidewaysAsync(page));
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"tablet-{width}x{height}-phone.png") });
    }

    [Fact]
    public async Task A_ring_empties_and_says_when_its_done()
    {
        var page = await OpenAsync(await StartAsync(), 1180, 820);
        await page.ClickAsync("#d-timer-1");
        var ring = page.Locator(".cook-rings .timer--ring circle[data-ring]");
        async Task<double> LeftAsync() => double.Parse((await ring.GetAttributeAsync("stroke-dasharray"))!.Split(' ')[0], CultureInfo.InvariantCulture);
        var before = await LeftAsync();
        await page.WaitForFunctionAsync("was => parseFloat(document.querySelector('.cook-rings circle[data-ring]').getAttribute('stroke-dasharray')) < was", before);

        // One that has run out here says so at once, by a word on a solid disc, before the server's "Stop alarm" comes. The answer is held back to see it.
        await page.RouteAsync("**/_live?**", route => route.AbortAsync());
        await page.EvaluateAsync("() => document.querySelector('.cook-rings .timer--ring').setAttribute('data-timer-end', new Date(Date.now() - 1000).toISOString())");
        await Expect(page.Locator(".cook-rings .ring__word--done")).ToBeVisibleAsync();
        await Expect(page.Locator(".cook-rings .ring .timer__time")).ToBeHiddenAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pressing_a_block_goes_to_its_step_and_everything_works_without_script(bool javaScript)
    {
        var page = await OpenAsync(await StartAsync(), 1180, 820, javaScript);
        await Expect(page.Locator(".cook-strip__step")).ToHaveCountAsync(4);
        await Expect(page.Locator(".cook-strip__end")).ToContainTextAsync("Eat");
        await page.ClickAsync("#d-strip-3");
        await page.WaitForURLAsync(u => u.EndsWith("?step=3", StringComparison.Ordinal));
        await Expect(page.Locator("#d-strip-3")).ToHaveClassAsync(new Regex("is-here"));

        await page.ClickAsync("#d-timer-3");
        await page.GetByRole(AriaRole.Button, new() { Name = "Pause Simmer the sauce" }).ClickAsync();
        await Expect(page.Locator(".cook-rings .ring")).ToContainTextAsync("Paused");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reset Simmer the sauce" }).ClickAsync();
        // Put back, it can be started again.
        await Expect(page.Locator("#d-timer-3")).ToHaveTextAsync("Start");

        await page.ClickAsync("#d-prev");
        await Expect(page.Locator("#d-step-h")).ToHaveTextAsync("Step 2 of 4");
        await page.Locator(".cook-board__ticks button").First.ClickAsync();
        await Expect(page.Locator(".cook-board__ticks button").First).ToHaveAttributeAsync("aria-checked", "true");
        await page.ClickAsync("#d-next");
        await Expect(page.Locator("#d-step-h")).ToHaveTextAsync("Step 3 of 4");
        await Expect(page.Locator("#d-strip-2")).ToHaveClassAsync(new Regex("is-done"));
    }

    [Fact]
    public async Task What_was_scrolled_stays_where_it_was_through_a_swap_but_not_to_another_step()
    {
        var page = await OpenAsync(await StartAsync(), 1180, 820);
        const string top = "() => document.querySelector('.cook-board__steps').scrollTop";
        await page.EvaluateAsync("() => { document.querySelector('.cook-board__steps').scrollTop = 120; }");
        await page.ClickAsync(".cook-board__ticks button >> nth=0");
        await Expect(page.Locator(".cook-board__ticks button").First).ToHaveAttributeAsync("aria-checked", "true");
        Assert.Equal(120, await page.EvaluateAsync<double>(top), 1.0);
        await page.ClickAsync("#d-next");
        await Expect(page.Locator("#d-step-h")).ToHaveTextAsync("Step 2 of 4");
        Assert.Equal(0, await page.EvaluateAsync<double>(top), 1.0);
    }
}
