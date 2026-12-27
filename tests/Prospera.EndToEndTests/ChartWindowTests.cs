using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>The map under a long chart, whose window says which part is drawn (js/charts.js).</summary>
public sealed class ChartWindowTests(E2eFixture fixture)
{
    private string values = "", whatIf = "";

    /// <summary>
    /// The script draws a chart as the server does. Each is moved away from where it opens and back, and compared with what came.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moved_away_and_back_a_chart_is_as_the_server_drew_it(bool phone)
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync(phone: phone);
        var found = new List<string>();
        var charts = 0;
        foreach (var url in new[] { "/prospera/net-worth", "/prospera/overview?range=5-years", "/prospera/overview?range=all", await scene.GoalAsync("Emergency fund"), await scene.GoalAsync("Boat"), await scene.GoalAsync("Trip"), "/prospera/forecast?show=balances", "/prospera/forecast?show=worth", "/prospera/forecast?show=debts", "/prospera/forecast?show=balances&people=1", "/prospera/forecast?show=worth&people=1", "/prospera/forecast?show=debts&people=1", "/prospera/forecast?show=worth&years=30", $"/prospera/week?budget={scene.Alex.Id}", "/prospera/shares", scene.Holding, "/prospera/whatif", "/prospera/whatif?show=worth", values, whatIf, whatIf + "?show=worth" })
        {
            await page.GotoAsync(scene.Host.BaseUrl + url);
            await Expect(page.Locator("#app [data-later]")).ToHaveCountAsync(0);
            foreach (var window in await page.Locator(".chart-window").AllAsync())
            {
                charts++;
                found.AddRange((await window.EvaluateAsync<string[]>("""
                    async window => {
                        const svg = [...window.parentElement.querySelectorAll('[data-plot] > svg')].find(s => s.getClientRects().length);
                        const frame = () => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
                        const parts = () => {
                            const all = {};
                            for (const el of svg.querySelectorAll('*')) {
                                if (el.closest('defs') || ['title', 'g'].includes(el.tagName)) continue;
                                const key = `${el.tagName} ${(el.getAttribute('class') ?? '').trim()} ${el.children.length ? '' : el.textContent}`;
                                const numbers = ['d', 'x', 'y', 'x1', 'x2', 'y1', 'y2', 'cx', 'cy', 'width', 'height', 'dy'].flatMap(a => (el.getAttribute(a) ?? '').match(/-?\d+(\.\d+)?/g) ?? []).map(Number);
                                (all[key] ??= []).push(numbers);
                            }
                            return all;
                        };
                        const range = window.querySelector('.window-shown').textContent, before = parts(), edge = window.querySelector('.window-edge');
                        edge.dispatchEvent(new KeyboardEvent('keydown', { key: 'PageUp', bubbles: true }));
                        await frame();
                        const wrong = [];
                        const moved = parts();
                        if (JSON.stringify(moved) === JSON.stringify(before)) wrong.push('it did not move');
                        if (/NaN|undefined|Infinity/.test(svg.innerHTML)) wrong.push('it has no place for something');
                        window.querySelector('.window-reset').click();
                        await frame();
                        const after = parts();
                        for (const key of new Set([...Object.keys(before), ...Object.keys(after)])) {
                            const [one, two] = [before[key] ?? [], after[key] ?? []];
                            const same = one.length === two.length && one.every((n, i) => n.length === two[i].length && n.every((v, j) => Math.abs(v - two[i][j]) < .15));
                            if (!same) wrong.push(`${key}: ${JSON.stringify(one).slice(0, 160)} became ${JSON.stringify(two).slice(0, 160)}`);
                        }
                        if (window.querySelector('.window-shown').textContent !== range) wrong.push('its dates changed');
                        return wrong.map(w => `${window.id}: ${w}`);
                    }
                    """)).Select(w => $"{url} {w}"));
            }
        }

        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found.Take(30)));
        Assert.True(charts >= 18, $"Only {charts} charts.");
    }

    [Fact]
    public async Task The_window_reaches_everything_recorded_and_the_scale_and_tooltip_follow()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/goals");
        await page.OpenPanelAsync("Boat");
        var chart = page.Locator("#over .chart");
        await chart.ScrollIntoViewIfNeededAsync();
        var (shown, map, plot) = (chart.Locator(".window-shown"), chart.Locator(".window-map"), chart.Locator("[data-plot] > svg:visible"));
        await Expect(chart.Locator("..").Locator(".legend .key").First).ToHaveTextAsync("Saved, then forecast");
        await Expect(shown).ToHaveTextAsync(new Regex("^Dec 2025 to "));
        var axis = await plot.Locator("text").AllTextContentsAsync();

        // Pull the right edge back past today, then take the window to the start by its middle.
        var box = (await map.BoundingBoxAsync())!;
        var y = box.Y + box.Height / 2;
        await DragAsync(page, box.X + box.Width - 2, box.X + box.Width * .75f, y);
        await Expect(shown).Not.ToHaveTextAsync(new Regex("202[89]$"));
        var part = (await chart.Locator(".window-part").BoundingBoxAsync())!;
        await DragAsync(page, part.X + part.Width / 2, box.X - 50, y);
        await Expect(shown).ToHaveTextAsync(new Regex("^Mar 2019 to "));
        await Expect(chart.GetByRole(AriaRole.Button, new() { Name = "Earlier" })).ToHaveAttributeAsync("aria-disabled", "true");

        // $1,000 at first and $100 more each January: a scale and dates of its own.
        Assert.NotEqual(axis, await plot.Locator("text").AllTextContentsAsync());
        // The recent pace begins today, so there is none of it here.
        await Expect(plot.GetByText("Recent pace")).ToHaveCountAsync(0);
        await plot.Locator(".hit").First.HoverAsync(new() { Force = true });
        await Expect(page.Locator(".chart-tip-date")).ToHaveTextAsync("Mar 2019");
        await Expect(page.Locator(".chart-tip .key").First).ToHaveTextAsync("Saved");
        await Expect(page.Locator(".chart-tip-value").First).ToHaveTextAsync("$1,000");
        await Expect(plot.Locator(".chart-at .dot")).ToHaveCountAsync(2);

        // Buttons, and back again.
        await page.Mouse.MoveAsync(1, 1);
        var before = await shown.TextContentAsync();
        await chart.GetByRole(AriaRole.Button, new() { Name = "Later" }).ClickAsync();
        await Expect(shown).Not.ToHaveTextAsync(before!);
        await Expect(page.Locator("[aria-live=polite]").Last).ToHaveTextAsync((await shown.TextContentAsync())!);
        await chart.GetByRole(AriaRole.Button, new() { Name = "Reset" }).ClickAsync();
        await Expect(shown).ToHaveTextAsync(new Regex("^Dec 2025 to "));
    }

    [Fact]
    public async Task Each_edge_is_a_slider_and_the_arrow_keys_on_the_chart_take_the_window_along()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/overview?range=5-years");
        var window = page.Locator("#history-chart-window");
        var first = window.GetByRole(AriaRole.Slider, new() { Name = "First date shown" });
        var from = int.Parse((await first.GetAttributeAsync("aria-valuenow"))!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(from > 20);
        await first.FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(first).ToHaveAttributeAsync("aria-valuenow", $"{from + 1}");
        await Expect(first).ToHaveAttributeAsync("aria-valuetext", new Regex(@"^\w+ \d{4}$"));

        var plot = page.Locator(".chart:has(#history-chart-window) [data-plot]:visible");
        await plot.FocusAsync();
        await page.Keyboard.PressAsync("Home");
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.Keyboard.PressAsync("ArrowLeft");
        await Expect(first).ToHaveAttributeAsync("aria-valuenow", $"{from - 1}");
        await Expect(page.Locator(".chart-tip-date")).ToHaveTextAsync((await first.GetAttributeAsync("aria-valuetext"))!);
        // It is still there once the next frame is drawn.
        await page.WaitForTimeoutAsync(100);
        await Expect(plot.Locator(".chart-at, .is-at")).ToHaveCountAsync(1);
    }

    private const string ToTheMap = "e => { const b = e.closest('.over-body'); b.scrollTo({ top: e.getBoundingClientRect().top + b.scrollTop - 660, behavior: 'instant' }); }";

    [Fact]
    public async Task A_thumb_moves_it_and_the_page_still_scrolls()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync(phone: true, touch: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/goals");
        await page.Locator(".gauge--goal a", new() { HasText = "Emergency fund" }).TapAsync();
        await Expect(page.Locator("#over[open] #panel")).ToBeVisibleAsync();
        await page.EvaluateAsync("Promise.allSettled(document.getElementById('over').getAnimations({ subtree: true }).map(a => a.finished))");
        // In its panel, which is what scrolls.
        var (chart, panel) = (page.Locator("#over .chart"), page.Locator("#over .over-body"));
        var (shown, map) = (chart.Locator(".window-shown"), chart.Locator(".window-map"));
        await map.EvaluateAsync(ToTheMap);
        var box = (await map.BoundingBoxAsync())!;
        var (x, y) = (box.X + 30, box.Y + box.Height / 2);
        var opened = await shown.TextContentAsync();
        var finger = await page.Context.NewCDPSessionAsync(page);

        // Up the page, starting on the map: the page scrolls and the window stays.
        var top = await panel.EvaluateAsync<double>("e => e.scrollTop");
        await SwipeAsync(0, -10);
        Assert.True(await panel.EvaluateAsync<double>("e => e.scrollTop") > top + 60);
        await Expect(shown).ToHaveTextAsync(opened!);

        // The page glides on after a flick, and a tap then only stops it.
        for (var (last, now) = (-1d, 0d); last != now; await page.WaitForTimeoutAsync(200)) (last, now) = (now, await panel.EvaluateAsync<double>("e => e.scrollTop"));

        // Along the map: the window moves and the page stays.
        await map.EvaluateAsync(ToTheMap);
        top = await panel.EvaluateAsync<double>("e => e.scrollTop");
        await page.Touchscreen.TapAsync(x, y);
        await Expect(shown).Not.ToHaveTextAsync(opened!);
        var tapped = await shown.TextContentAsync();
        await SwipeAsync(8, 1);
        await Expect(shown).Not.ToHaveTextAsync(tapped!);
        Assert.Equal(top, await panel.EvaluateAsync<double>("e => e.scrollTop"));
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));

        async Task SwipeAsync(float across, float down)
        {
            await TouchAsync("touchStart", 0);
            for (var i = 1; i <= 12; i++) await TouchAsync("touchMove", i);
            await finger.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = "touchEnd", ["touchPoints"] = Array.Empty<object>() });
            await page.WaitForTimeoutAsync(100);
            Task TouchAsync(string type, int step) => finger.SendAsync("Input.dispatchTouchEvent",
                new() { ["type"] = type, ["touchPoints"] = new object[] { new Dictionary<string, object> { ["x"] = x + across * step, ["y"] = y + down * step } } });
        }
    }

    [Fact]
    public async Task A_chart_that_comes_later_has_both_and_keeps_its_place_until_the_page_is_left()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?show=worth");
        await page.EvaluateAsync("window.kept = 1");
        var (shown, later) = (page.Locator("#net-worth-window .window-shown"), page.Locator("#net-worth-window"));
        await later.GetByRole(AriaRole.Slider, new() { Name = "Last date shown" }).PressAsync("PageDown");
        await later.GetByRole(AriaRole.Slider, new() { Name = "Last date shown" }).PressAsync("PageDown");
        var place = (await shown.TextContentAsync())!;

        // The same panel again by htmx, as a forecast that is worked out after its page has opened.
        await later.EvaluateAsync("e => e.setAttribute('data-old', '')");
        await page.EvaluateAsync("htmx.ajax('GET', location.href, { target: 'section[aria-labelledby=ahead]', select: 'section[aria-labelledby=ahead]', swap: 'outerHTML' })");
        await Expect(page.Locator("#net-worth-window[data-ready]:not([data-old])")).ToHaveCountAsync(1);
        await Expect(shown).ToHaveTextAsync(place);
        await page.Locator(".chart:has(#net-worth-window) [data-plot]:visible").HoverAsync();
        await Expect(page.Locator(".chart-tip")).ToBeVisibleAsync();

        // Opened again, it begins again.
        await page.EvaluateAsync("document.querySelector('nav.tabs a[href=\"/prospera/goals\"]').click()");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Goals");
        await page.EvaluateAsync("document.querySelector('.subtabs a[href=\"/prospera/forecast\"]').click()");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Forecast");
        await page.GetByRole(AriaRole.Link, new() { Name = "Net worth", Exact = true }).Locator("visible=true").ClickAsync();
        await Expect(shown).Not.ToHaveTextAsync(place);
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));
    }

    [Fact]
    public async Task Without_a_script_there_is_no_map()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync(javaScript: false);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/goals");
        await page.OpenPanelAsync("Emergency fund", javaScript: false);
        await Expect(page.Locator(".chart svg[role=img]:visible").First).ToBeVisibleAsync();
        await Expect(page.Locator(".chart-window:visible")).ToHaveCountAsync(0);
    }

    private async Task<Scene> SetUpAsync()
    {
        var scene = await Scene.StartAsync(fixture);
        whatIf = (await scene.SetUpAsync()).Scenario;
        values = await LongAgoAsync(scene);
        return scene;
    }

    /// <summary>Savings since March 2019 that a goal is on, and a boat valued each quarter since 2020. Gives the boat's page.</summary>
    internal static async Task<string> LongAgoAsync(Scene scene)
    {
        var savings = await AddAsync("Old savings", AccountKind.Savings, BalanceSource.Transactions, 100_000);
        for (var year = 2020; year <= 2026; year++)
            await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = savings.Id, Date = Scene.Day(new(year, 1, 10)), AmountCents = 10_000, Description = "Deposit" });
        await scene.Api.CallAsync<Goal>(HttpMethod.Post, "/prospera/v1/goals", new CreateGoalRequest { Name = "Boat", AccountId = savings.Id, TargetCents = 500_000, TargetDate = Scene.Day(new(2028, 6, 30)) });
        var boat = await AddAsync("Old boat", AccountKind.Property, BalanceSource.Values, 0);
        for (var i = 0; i < 24; i++)
            await scene.Api.CallAsync<RecordedValue>(HttpMethod.Put, $"/prospera/v1/accounts/{boat.Id}/values", new RecordValueRequest { Date = Scene.Day(new DateOnly(2020, 2, 14).AddMonths(3 * i)), AmountCents = 9_000_000 - 110_050 * i });
        return $"/prospera/accounts/{boat.Id}";

        Task<Account> AddAsync(string name, AccountKind kind, BalanceSource source, long opening) =>
            scene.Api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
            {
                Name = name, Kind = kind, OpeningDate = Scene.Day(new(2019, 3, 5)), OpeningBalanceCents = opening, Source = source,
                Owners = { new AccountOwner { PersonId = scene.Alex.Id, BasisPoints = 10000 } },
            });
    }

    private static async Task DragAsync(IPage page, float from, float to, float y)
    {
        await page.Mouse.MoveAsync(from, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(to, y, new() { Steps = 8 });
        await page.Mouse.UpAsync();
    }
}
