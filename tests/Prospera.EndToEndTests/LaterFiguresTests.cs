using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Pages that open at once with grey shapes, and get their figures when those are worked out.</summary>
public sealed class LaterFiguresTests(E2eFixture fixture) : IAsyncLifetime
{
    private const string Later = "[data-later]", Busy = "#later-status";

    private Scene scene = null!;
    private string whatIf = "";

    public async ValueTask InitializeAsync()
    {
        scene = await Scene.StartAsync(fixture);
        (_, whatIf) = await scene.SetUpAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (scene is not null) await scene.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_page_opens_with_shapes_that_its_figures_replace_without_moving_what_is_above(bool phone)
    {
        var page = await scene.SignInAsync(phone: phone);
        foreach (var address in new[] { "/prospera/whatif", whatIf, "/prospera/forecast", "/prospera/forecast?show=balances", "/prospera/forecast?show=worth", "/prospera/forecast?show=debts", "/prospera/goals", E2eHost.Overview })
        {
            await ChangeAsync();
            var figures = await HoldAsync(page);
            await page.GotoAsync(scene.Host.BaseUrl + address);
            await Expect(page.Locator(Later).First).ToBeVisibleAsync();
            await Expect(page.Locator(Busy)).ToHaveTextAsync("Working this out");
            Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
            var axe = await page.RunAxe(new AxeRunOptions { ResultTypes = [ResultType.Violations] });
            Assert.True(axe.Violations.Length == 0, $"{address}: {string.Join(" | ", axe.Violations.Select(v => v.Help))}");
            var before = await TopsAsync(page);

            figures.SetResult();

            await Expect(page.Locator(Later)).ToHaveCountAsync(0);
            await Expect(page.Locator(Busy)).ToHaveTextAsync("");
            Assert.False(await page.Locator(".shape").First.IsVisibleAsync());
            // The first panel is where its shape was, but for a line of text above it on a what-if's page. So is the graph in What if.
            var after = await TopsAsync(page);
            Assert.True(Math.Abs(before[0] - after[0]) <= (address == whatIf ? 26 : 2), $"{address}: {before[0]} became {after[0]}");
            if (address == "/prospera/whatif") Assert.True(Math.Abs(before[1] - after[1]) <= 2, $"{address}: its graph went from {before[1]} to {after[1]}");
            await page.UnrouteAsync("**/*");
        }

        // The last one is remembered now.
        await page.GotoAsync(scene.Host.BaseUrl + E2eHost.Overview);
        Assert.Equal(0, await page.Locator(Later).CountAsync());
    }

    [Fact]
    public async Task Late_charts_have_tooltips_and_what_was_ticked_meanwhile_stays()
    {
        var page = await scene.SignInAsync(phone: true);
        await ChangeAsync();
        var figures = await HoldAsync(page);
        await Follow(page, "/prospera/whatif");
        await Expect(page.Locator(Later).First).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Compare Rates rise 0.5" }).UncheckAsync();
        await page.EvaluateAsync("document.getElementById('main').scrollTo(0, 60)");

        figures.SetResult();

        await Expect(page.Locator("#against-plan")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "Compare Rates rise 0.5" })).Not.ToBeCheckedAsync();
        Assert.Equal(60, await page.EvaluateAsync<int>("Math.round(document.getElementById('main').scrollTop)"));
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.NoTooltip));
        Assert.NotEqual(0, await page.Locator("[data-plot]").CountAsync());

        // So does the map under a long one.
        var map = page.Locator(".chart-window").First;
        var all = (await map.Locator(".window-shown").TextContentAsync())!;
        await map.GetByRole(AriaRole.Slider, new() { Name = "Last date shown" }).PressAsync("PageDown");
        await Expect(map.Locator(".window-shown")).Not.ToHaveTextAsync(all);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(0)]
    public async Task Figures_that_dont_load_say_so_and_can_be_asked_for_again(int status)
    {
        var page = await scene.SignInAsync();
        await ChangeAsync();
        await page.RouteAsync("**/*", r => !IsWhole(r) ? r.ContinueAsync() : status == 0 ? r.AbortAsync() : r.FulfillAsync(new() { Status = status }));
        await page.GotoAsync(scene.Host.BaseUrl + whatIf);

        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("These figures didn't load");
        await Expect(page.Locator("#later-answer .shape").First).ToBeHiddenAsync();

        await page.UnrouteAsync("**/*");
        await page.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();

        await Expect(page.Locator("#cash")).ToBeVisibleAsync();
        await Expect(page.Locator(Later)).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task An_ended_session_signs_in_again()
    {
        var page = await scene.SignInAsync();
        await ChangeAsync();
        var figures = await HoldAsync(page);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast");
        await Expect(page.Locator(Later)).ToBeVisibleAsync();
        await page.Context.ClearCookiesAsync();

        figures.SetResult();

        // The provider asks for a name, as it does of anyone.
        await Expect(page.Locator("input[name=username]")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Going_on_drops_the_figures_and_going_back_or_to_a_place_in_a_page_waits_for_them()
    {
        var page = await scene.SignInAsync();
        await ChangeAsync();
        var figures = await HoldAsync(page);
        await Follow(page, "/prospera/forecast");
        await Expect(page.Locator(Later)).ToBeVisibleAsync();
        await Follow(page, "/prospera/accounts");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        figures.SetResult();
        await page.WaitForTimeoutAsync(500);
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await Expect(page.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);

        // Back asks for the page whole, so that it can be as far down as it was.
        await ChangeAsync();
        await page.EvaluateAsync("window.seen = 0; new MutationObserver(() => { if (document.querySelector('[data-later]')) window.seen++; }).observe(document.body, { childList: true, subtree: true })");
        await page.GoBackAsync();
        await Expect(page.Locator("#cash-ahead")).ToBeVisibleAsync();
        await ChangeAsync();
        await Follow(page, whatIf + "#changes");
        await Expect(page.Locator("#changes")).ToBeFocusedAsync();
        Assert.Equal(0, await page.EvaluateAsync<int>("window.seen"));

        // Opened from the address bar it has shapes first, and then goes to its place.
        await ChangeAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await page.GotoAsync(scene.Host.BaseUrl + whatIf + "#changes");
        await Expect(page.Locator("#changes")).ToBeFocusedAsync();
        await Expect(page.Locator("#changes")).ToBeInViewportAsync();
    }

    [Fact]
    public async Task Without_a_script_a_page_comes_whole_even_if_the_browser_ran_one_before()
    {
        var page = await scene.SignInAsync(javaScript: false);
        await ChangeAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?years=5");
        await Expect(page.Locator("#cash-ahead")).ToBeVisibleAsync();

        await page.Context.AddCookiesAsync([new() { Name = "prospera.script", Value = "1", Domain = "localhost", Path = "/prospera" }]);
        await ChangeAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?years=5");

        await Expect(page.Locator("#cash-ahead")).ToBeVisibleAsync();
        await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/prospera/forecast?years=5");
        Assert.DoesNotContain(await page.Context.CookiesAsync(), c => c.Name == "prospera.script");

        // What is compared can be changed on a phone too.
        await page.SetViewportSizeAsync(390, 844);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/whatif");
        await Expect(page.Locator(".compare input").First).ToBeVisibleAsync();
    }

    [Fact]
    public async Task The_shapes_keep_still_for_those_who_ask()
    {
        var page = await scene.SignInAsync();
        await ChangeAsync();
        await HoldAsync(page);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast");
        const string moves = "getComputedStyle(document.querySelector('.shape')).animationName";
        Assert.Equal("shape", await page.EvaluateAsync<string>(moves));

        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });

        Assert.Equal("none", await page.EvaluateAsync<string>(moves));
    }

    [Fact]
    public async Task On_a_phone_what_if_leads_with_the_graph_and_the_choices_follow()
    {
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/whatif?years=5");
        await Expect(page.Locator(Later)).ToHaveCountAsync(0);
        await Expect(page.Locator(".compare input:checked")).ToHaveCountAsync(1);
        // More than half of the first graph is on the first screen, above the tabs.
        var graph = (await page.Locator("main figure.chart").First.BoundingBoxAsync())!;
        var tabs = (await page.Locator("nav.tabs").BoundingBoxAsync())!;
        Assert.True(graph.Y + graph.Height / 2 < tabs.Y, $"the graph is at {graph.Y}, {graph.Height} high, and the tabs at {tabs.Y}");

        await page.Locator(".compare input").First.UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();

        // With nothing chosen the choices are still there.
        await Expect(page.GetByText("Tick a what-if and press Compare")).ToBeVisibleAsync();
        await Expect(page.Locator(".compare input").First).ToBeVisibleAsync();
    }

    /// <summary>Any change, so that no forecast is remembered.</summary>
    private Task ChangeAsync() => scene.SpendAsync(Scene.Today, -1_00, "Corner Grocer", "Groceries");

    private static bool IsWhole(IRoute route) => route.Request.Headers.GetValueOrDefault("x-prospera-page") == "whole";

    /// <summary>Holds back what a page's figures come from until the source is set.</summary>
    private static async Task<TaskCompletionSource> HoldAsync(IPage page)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/*", async route =>
        {
            if (IsWhole(route)) await ready.Task;
            try { await route.ContinueAsync(); }
            catch (PlaywrightException) { /* the page has gone on */ }
        });
        return ready;
    }

    /// <summary>As a link to it does.</summary>
    private static Task Follow(IPage page, string address) => page.EvaluateAsync("""
        to => {
            const a = document.createElement('a');
            a.href = to;
            document.querySelector('main').append(a);
            a.click();
        }
        """, address);

    /// <summary>Where the first panel with late figures starts, and the first graph.</summary>
    private static Task<double[]> TopsAsync(IPage page) => page.EvaluateAsync<double[]>("""
        () => ['main :is(.later :is(.panel, .part), .panel > .later > *, .part > .later > *)', 'main .later figure.chart'].map(s => [...document.querySelectorAll(s)].find(e => e.checkVisibility()))
            .map(e => e ? e.getBoundingClientRect().top + document.getElementById('main').scrollTop : -1)
        """);
}
