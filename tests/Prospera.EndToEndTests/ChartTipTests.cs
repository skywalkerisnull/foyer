using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>The tooltip on a chart (js/charts.js): by mouse, finger and keyboard. PageCheckTests looks for one on every chart.</summary>
public sealed class ChartTipTests(E2eFixture fixture)
{
    private const string Awkward = "<b id=\"oops\">Shed</b> & co; $5: x";

    [Fact]
    public async Task A_mouse_anywhere_over_a_date_shows_what_every_line_holds_there()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + await scene.GoalAsync("Emergency fund"));
        await page.FiguresAsync();
        var chart = Drawing(page);
        // What the server wrote for each date, before the script takes it away.
        var written = await WrittenAsync(chart);
        Assert.StartsWith("Today: ", written[Past(written)], StringComparison.Ordinal);
        Assert.DoesNotContain("Recent pace", written[0], StringComparison.Ordinal);

        foreach (var (at, down) in new[] { (0, .2), (Past(written) + 3, .95), (written.Count - 1, .5) })
        {
            await MoveToAsync(page, chart, at, down);

            await Expect(Tip(page)).ToBeVisibleAsync();
            Assert.Equal(written[at], await ReadAsync(page));
            await Expect(page.Locator(".chart-tip-ahead")).ToHaveCountAsync(at > Past(written) ? 1 : 0);
            await Expect(chart.Locator(".chart-at line")).ToHaveCountAsync(1);
            await Expect(chart.Locator(".chart-at .dot")).ToHaveCountAsync(written[at].Split("; ").Length);
        }

        // Only one tooltip: the browser has nothing left to show.
        await Expect(chart.Locator("title")).ToHaveCountAsync(0);
        await Expect(chart).ToHaveAttributeAsync("aria-label", new Regex("each month's end"));
        Assert.Equal("none", await Tip(page).EvaluateAsync<string>("e => getComputedStyle(e).pointerEvents"));

        await page.Mouse.MoveAsync(1, 1);
        await Expect(Tip(page)).ToBeHiddenAsync();
        await Expect(page.Locator(".chart-at")).ToHaveCountAsync(0);

        // Columns are shaded instead.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast");
        await page.FiguresAsync();
        var columns = page.Locator("svg:visible:has(.col-in)");
        var months = await WrittenAsync(columns);
        await MoveToAsync(page, columns, 2, .1);
        Assert.Equal(months[2], await ReadAsync(page));
        await Expect(columns.Locator(".is-at > .hit")).ToHaveCountAsync(1);
        await Expect(columns.Locator(".chart-at line")).ToHaveCountAsync(0);
    }

    /// <summary>Between which amounts the money at hand is likely to be is read as one amount, and has no line of its own.</summary>
    [Fact]
    public async Task A_likely_range_is_in_the_tooltip_whole()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?years=1");
        await page.FiguresAsync();
        var chart = page.Locator("section[aria-labelledby=at-hand] svg:visible:has(.hit)");
        // The scene's records are too short to have one, so it is written here as the server does.
        await chart.EvaluateAsync("""
            svg => {
                svg.closest('.chart').dataset.series = '[["Money at hand","s-base"],["Likely",null]]';
                svg.querySelectorAll('.hit title').forEach(title => { title.textContent += '; Likely \u2212$1,000 to $63,000'; });
            }
            """);
        var written = await WrittenAsync(chart);

        await MoveToAsync(page, chart, written.Count - 1, .5);

        Assert.Equal(written[^1], await ReadAsync(page));
        await Expect(Tip(page)).ToContainTextAsync("\u2212$1,000 to $63,000");
        await Expect(chart.Locator(".chart-at .dot")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Each_persons_part_follows_what_they_add_up_to()
    {
        await using var scene = await SetUpAsync();
        await ShareAsync(scene);
        var page = await scene.SignInAsync(colorScheme: ColorScheme.Dark);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?people=1");
        await page.FiguresAsync();
        var cash = page.Locator("svg:visible:has(.col-in)");
        var written = (await WrittenAsync(cash))[3];
        await MoveToAsync(page, cash, 3, .5);

        Assert.Matches(@"^\w+ \d{4}: Money in \$[\d,]+ \(Alex \$[\d,]+, Sam \$[\d,]+\); Money out \$[\d,]+ \(Alex \$[\d,]+, Sam \$[\d,]+\)$", written);
        Assert.Equal(Regex.Replace(written, @" \(|, (?=\D)", "; ").Replace(")", "", StringComparison.Ordinal), await ReadAsync(page));
        await Expect(Tip(page).Locator(".chart-tip-part")).ToHaveTextAsync(["Alex", "Sam", "Alex", "Sam"]);

        // Bands: the total, and a dot on the top of each part.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?people=1&show=debts");
        await page.FiguresAsync();
        var owed = page.Locator("figure:has(#debts-wide) svg:visible, figure:has([aria-label*='owed at each']) svg:visible").First;
        written = (await WrittenAsync(owed))[9];
        await MoveToAsync(page, owed, 9, .5);
        Assert.Contains("Owed in all $", written, StringComparison.Ordinal);
        Assert.Equal(written, await ReadAsync(page));
        await Expect(owed.Locator(".chart-at .dot")).ToHaveCountAsync(2);

        // A small chart has the same.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?people=1&show=balances");
        await page.FiguresAsync();
        await page.Locator(".multiples svg[role=img]:has(.band)").First.HoverAsync();
        await Expect(Tip(page).Locator(".chart-tip-value")).ToHaveCountAsync(3);
        await Expect(Tip(page).Locator(".key").Nth(1).Locator("svg")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Without_a_script_the_browser_shows_it()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync(javaScript: false);
        await page.GotoAsync(scene.Host.BaseUrl + await scene.GoalAsync("Emergency fund"));
        await page.FiguresAsync();

        Assert.Matches(@"^\w+ \d{4}: Saved \$[\d,]+; Goal \$[\d,]+$", await Drawing(page).Locator(".hit title").First.TextContentAsync() ?? "");
        await Expect(page.Locator("[data-plot], .chart-tip")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_finger_taps_or_drags_along_and_still_scrolls()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync(phone: true, touch: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/goals");
        // By a finger, which leaves no mouse behind.
        await page.Locator(".gauge--goal a", new() { HasText = "Emergency fund" }).TapAsync();
        await Expect(page.Locator("#over[open] #panel")).ToBeVisibleAsync();
        await page.FiguresAsync();
        await page.EvaluateAsync("Promise.allSettled(document.getElementById('over').getAnimations({ subtree: true }).map(a => a.finished))");
        // In its panel, which is what scrolls.
        var chart = page.Locator("#over .chart svg[role=img]:visible").First;
        var panel = page.Locator("#over .over-body");
        await chart.EvaluateAsync("e => { const b = e.closest('.over-body'); b.scrollTo({ top: e.getBoundingClientRect().top + b.scrollTop - 300, behavior: 'instant' }); }");
        var box = (await chart.BoundingBoxAsync())!;
        var (middle, down) = (box.X + box.Width / 2, box.Y + box.Height / 2);

        await page.Touchscreen.TapAsync(middle, down);
        await Expect(Tip(page)).ToBeVisibleAsync();
        var first = await ReadAsync(page);
        // Above the chart, where the finger doesn't hide it.
        Assert.True((await Tip(page).BoundingBoxAsync())!.Y < box.Y);

        // It goes along with the chart as the panel scrolls.
        var apart = (await Tip(page).BoundingBoxAsync())!.Y - box.Y;
        await panel.EvaluateAsync("e => e.scrollBy({ top: -40, behavior: 'instant' })");
        await page.WaitForTimeoutAsync(100);
        Assert.Equal(apart, (await Tip(page).BoundingBoxAsync())!.Y - (await chart.BoundingBoxAsync())!.Y, 1.0);
        await panel.EvaluateAsync("e => e.scrollBy({ top: 40, behavior: 'instant' })");

        await page.Touchscreen.TapAsync(middle, 80);
        await Expect(Tip(page)).ToBeHiddenAsync();

        var finger = await page.Context.NewCDPSessionAsync(page);
        await TouchAsync("touchStart", middle);
        for (var x = 0; x <= 60; x += 10) await TouchAsync("touchMove", middle + x);
        await Expect(Tip(page)).ToBeVisibleAsync();
        Assert.NotEqual(first, await ReadAsync(page));
        await finger.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = "touchEnd", ["touchPoints"] = Array.Empty<object>() });
        await Expect(Tip(page)).ToBeVisibleAsync();
        await page.Touchscreen.TapAsync(middle, 80);

        var before = await panel.EvaluateAsync<double>("e => e.scrollTop");
        await TouchAsync("touchStart", middle);
        for (var y = 10; y <= 120; y += 10) await TouchAsync("touchMove", middle, -y);
        await finger.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = "touchEnd", ["touchPoints"] = Array.Empty<object>() });
        var after = await panel.EvaluateAsync<double>("e => e.scrollTop");
        Assert.True(after > before + 60, $"It went from {before} to {after}, of {await panel.EvaluateAsync<double>("e => e.scrollHeight - e.clientHeight")}.");
        await Expect(Tip(page)).ToBeHiddenAsync();

        Task TouchAsync(string type, float x, float up = 0) => finger.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = type, ["touchPoints"] = new object[] { new Dictionary<string, object> { ["x"] = x, ["y"] = down + up } } });
    }

    [Fact]
    public async Task The_keyboard_moves_along_one_tab_stop_and_it_is_read_out()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/goals");
        await page.OpenPanelAsync("Emergency fund");
        await page.FiguresAsync();
        var chart = page.Locator("#over .chart svg[role=img]:visible").First;
        var written = await WrittenAsync(chart);
        // From the link before the chart, with Tab, as someone would.
        await page.Locator("#over .goal-now a").FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(chart.Locator("..")).ToBeFocusedAsync();
        Assert.Equal(written[0], await ReadAsync(page));

        foreach (var (key, at) in new[] { ("ArrowLeft", 0), ("ArrowRight", 1), ("ArrowRight", 2), ("ArrowLeft", 1), ("End", written.Count - 1), ("ArrowRight", written.Count - 1), ("Home", 0) })
        {
            await page.Keyboard.PressAsync(key);
            Assert.Equal(written[at], await ReadAsync(page));
        }

        await page.Keyboard.PressAsync("End");
        var last = Regex.Match(written[^1], @"Forecast (\S+);").Groups[1].Value;
        await Expect(page.Locator("[aria-live=polite]").Last).ToContainTextAsync($", forecast. Forecast {last}. ");

        await page.Keyboard.PressAsync("Escape");
        await Expect(Tip(page)).ToBeHiddenAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await Expect(Tip(page)).ToBeVisibleAsync();
        // One stop: the next is no longer in this chart, and the tooltip goes with the focus.
        await page.Keyboard.PressAsync("Tab");
        Assert.False(await chart.EvaluateAsync<bool>("e => e.parentElement.contains(document.activeElement)"));
        await Expect(Tip(page)).ToBeHiddenAsync();
    }

    [Fact]
    public async Task On_a_phone_it_stays_on_the_screen_and_off_its_point()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync(phone: true);
        foreach (var url in new[] { await scene.GoalAsync("Emergency fund"), "/prospera/forecast", "/prospera/forecast?show=balances", "/prospera/forecast?show=worth", "/prospera/forecast?show=debts", $"/prospera/accounts/{shed}" })
        {
            await page.GotoAsync(scene.Host.BaseUrl + url);
            await page.FiguresAsync();
            foreach (var chart in await page.Locator(".chart svg[role=img]:visible").AllAsync())
            {
                await chart.EvaluateAsync("e => e.scrollIntoView({ block: 'center', behavior: 'instant' })");
                var box = (await chart.BoundingBoxAsync())!;
                foreach (var part in new[] { .01, .2, .5, .8, .99 })
                {
                    await page.Mouse.MoveAsync((float)(box.X + box.Width * part), box.Y + box.Height / 2);
                    await Expect(Tip(page)).ToBeVisibleAsync();
                    var wrong = await page.EvaluateAsync<string>("""
                        () => {
                            const tip = document.querySelector('.chart-tip').getBoundingClientRect(), found = [];
                            if (tip.left < 0 || tip.right > innerWidth || tip.top < 0 || tip.bottom > innerHeight) found.push('off the screen');
                            if (document.documentElement.scrollWidth > innerWidth) found.push('scrolls sideways');
                            for (const dot of document.querySelectorAll('.chart-at .dot')) {
                                const at = dot.getBoundingClientRect();
                                if (at.left < tip.right && at.right > tip.left && at.top < tip.bottom && at.bottom > tip.top) found.push('covers its point');
                            }
                            return found.join();
                        }
                        """);
                    Assert.True(wrong.Length == 0, $"{url} at {part}: {wrong}");
                }
            }
        }
    }

    [Fact]
    public async Task It_goes_when_the_page_is_swapped_and_works_on_the_next()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + await scene.GoalAsync("Emergency fund"));
        await page.FiguresAsync();
        await page.EvaluateAsync("window.kept = 1");
        await MoveToAsync(page, Drawing(page), 3, .5);
        await Expect(Tip(page)).ToBeVisibleAsync();

        await page.EvaluateAsync("const a = document.createElement('a'); a.href = '/prospera/forecast'; document.querySelector('main').append(a); a.click()");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Forecast");
        await Expect(Tip(page)).ToBeHiddenAsync();
        await page.FiguresAsync();
        await page.EvaluateAsync("Promise.allSettled(document.getAnimations().map(a => a.finished))"); // while one page fades into the next, no part of it hears the pointer

        var chart = Drawing(page);
        var written = await WrittenAsync(chart);
        await MoveToAsync(page, chart, 5, .5);
        Assert.Equal(written[5], await ReadAsync(page));
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));
        await Expect(Tip(page)).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task A_name_is_only_ever_text()
    {
        await using var scene = await SetUpAsync();
        var page = await scene.SignInAsync();
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{shed}");
        await MoveToAsync(page, Drawing(page), 0, .5);

        await Expect(Tip(page).Locator(".key")).ToHaveTextAsync(Awkward);
        await Expect(Tip(page).Locator(".chart-tip-value")).ToHaveTextAsync("$20,000.00");
        await Expect(page.Locator("#oops")).ToHaveCountAsync(0);
    }

    private string shed = "";

    private async Task<Scene> SetUpAsync()
    {
        var scene = await Scene.StartAsync(fixture);
        await scene.SetUpAsync();
        shed = (await scene.AddAccountAsync(Awkward, AccountKind.Property, 0)).Id;
        foreach (var (month, cents) in new[] { (3, 2_000_000), (9, 2_500_050) })
            await scene.Api.CallAsync<RecordedValue>(HttpMethod.Put, $"/prospera/v1/accounts/{shed}/values", new RecordValueRequest { Date = Scene.Day(new(2026, month, 30)), AmountCents = cents });
        return scene;
    }

    /// <summary>The everyday account and the loan become half Sam's.</summary>
    internal static async Task ShareAsync(Scene scene)
    {
        var sam = await scene.Api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        foreach (var id in new[] { scene.Everyday.Id, scene.Loan.Id })
        {
            var now = await scene.Api.CallAsync<Account>(HttpMethod.Get, $"/prospera/v1/accounts/{id}");
            await scene.Api.CallAsync<Account>(HttpMethod.Put, $"/prospera/v1/accounts/{id}", new UpdateAccountRequest
            {
                Version = now.Version, Name = now.Name, Kind = now.Kind, Source = now.Source, OpeningDate = now.OpeningDate, OpeningBalanceCents = now.OpeningBalanceCents,
                Owners = { new AccountOwner { PersonId = scene.Alex.Id, BasisPoints = 5000 }, new AccountOwner { PersonId = sam.Id, BasisPoints = 5000 } },
            });
        }
    }

    /// <summary>What the server wrote for each date. The script takes it from a drawing it has read, and leaves the other's.</summary>
    private static async Task<IReadOnlyList<string>> WrittenAsync(ILocator chart) =>
        await chart.EvaluateAsync<string[]>("e => { const all = s => [...s.querySelectorAll('.hit title')].map(t => t.textContent), own = all(e); return own.length ? own : all([...e.closest('figure').querySelectorAll('svg[role=img]')].find(s => s !== e && all(s).length)); }");

    private static ILocator Drawing(IPage page) => page.Locator(".chart svg[role=img]:visible").First;

    private static ILocator Tip(IPage page) => page.Locator(".chart-tip");

    private static int Past(IReadOnlyList<string> written) => written.ToList().FindIndex(t => t.StartsWith("Today: ", StringComparison.Ordinal));

    /// <summary>To a date's column, part of the way down it.</summary>
    private static async Task MoveToAsync(IPage page, ILocator chart, int at, double down)
    {
        await chart.ScrollIntoViewIfNeededAsync();
        var box = (await chart.Locator(".hit").Nth(at).BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(box.X + box.Width / 2, (float)(box.Y + box.Height * down));
    }

    /// <summary>The tooltip as the server writes it: <c>Jan 2027: Forecast $15,820; Goal $18,000</c>.</summary>
    private static Task<string> ReadAsync(IPage page) => page.EvaluateAsync<string>("""
        () => {
            const tip = document.querySelector('.chart-tip'), text = e => e.textContent.trim();
            if (tip.hidden) return 'hidden';
            const names = [...tip.querySelectorAll(':scope > :not(.chart-tip-date, .chart-tip-value)')].map(text), values = [...tip.querySelectorAll('.chart-tip-value')].map(text);
            return tip.querySelector('.chart-tip-date').firstChild.data + ': ' + names.map((name, i) => name + ' ' + values[i]).join('; ');
        }
        """);
}
