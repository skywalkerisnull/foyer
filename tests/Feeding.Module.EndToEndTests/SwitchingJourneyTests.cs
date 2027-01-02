using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>From one child's page to another's: by the switcher, or on a phone by swiping.</summary>
public class SwitchingJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static async Task<int[]> ChildrenAsync(FeedingApp app, params string[] others)
    {
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", BirthDate = "2026-05-01" });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        List<int> ids = [1];
        foreach (var name in others) ids.Add((await api.PostAsync<Baby>("babies", new Baby { Name = name, BirthDate = "2025-02-01", ClientId = Rest.NewId() })).Id);
        for (var n = 0; n < ids.Count; n++)
        {
            await api.PostAsync<Feed>($"feeds?baby_id={ids[n]}", new Feed { Formula = true, FormulaMl = 111 * (n + 1), Time = Rest.Ago(1) });
            await api.PostAsync<Sleep>($"sleeps?baby_id={ids[n]}", new Sleep { StartTime = Rest.Ago(5), EndTime = Rest.Ago(4) });
        }

        return [.. ids];
    }

    private static ILocator Here(IPage page) => page.Locator("#main nav.kids [aria-current=page]");
    /// <summary>Who the top bar names, which is never anyone but the page's.</summary>
    private static ILocator Named(IPage page) => page.Locator("header .kid-said b");

    /// <summary>As a finger does it: by scrolling, which the browser brings to rest.</summary>
    private static Task SwipeAsync(IPage page, bool on) => page.Locator(".fd-strip").EvaluateAsync("(strip, on) => strip.scrollBy({ left: on ? strip.clientWidth : -strip.clientWidth, behavior: 'smooth' })", on);

    private static Task<double> OffAsync(IPage page) => page.EvaluateAsync<double>("() => { const s = document.querySelector('.fd-strip'); return Math.abs(s.scrollLeft - s.querySelector('.fd-pane').offsetLeft); }");

    private static async Task AtRestAsync(IPage page)
    {
        // Nor while the page before is still going: no tap gets through then, and Playwright would push the strip aside to try again.
        await page.WaitForFunctionAsync("() => { const s = document.querySelector('.fd-strip'); return s && !document.documentElement.matches(':active-view-transition') && !s.matches('.going') && Math.abs(s.scrollLeft - s.querySelector('.fd-pane').offsetLeft) < 2; }");
        Assert.False(await page.EvaluateAsync<bool>("() => document.getElementById('main').scrollWidth > document.getElementById('main').clientWidth || document.documentElement.scrollWidth > innerWidth"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Swiping_on_a_phone_goes_from_child_to_child(bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay", "Ash");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, dark);
        var (page, look) = (visit.Page, dark ? "dark" : "light");
        await Expect(Here(page)).ToHaveTextAsync("Wren");
        await AtRestAsync(page);
        // The first has nobody before them.
        await Expect(page.Locator(".fd-side")).ToHaveTextAsync(["Jay"]);
        await visit.LooksRightAsync($"switch-today-390-{look}");
        await SwipeAsync(page, on: true);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        await Expect(Named(page)).ToHaveTextAsync("Jay");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{ids[1]}");
        await Expect(page.Locator("#today .nows")).ToContainTextAsync("222 mL");
        await Expect(page.Locator("#today .nows")).Not.ToContainTextAsync("111 mL");
        Assert.EndsWith($"/feeding/today?baby={ids[1]}", page.Url, StringComparison.Ordinal);
        await AtRestAsync(page);
        await Expect(page.Locator(".fd-side")).ToHaveTextAsync(["Wren", "Ash"]);
        // Half way there, with the finger still down.
        await page.Locator(".fd-strip").EvaluateAsync("s => { s.style.scrollSnapType = 'none'; s.scrollLeft += 60; }");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        await visit.LooksRightAsync($"switch-half-390-{look}");
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        await page.Locator(".fd-strip").EvaluateAsync("s => { s.style.scrollSnapType = ''; }");
        await AtRestAsync(page);

        // The shell's tabs, which say no child, go by the one looked at.
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Timeline" }).ClickAsync();
        await Expect(page.Locator("#timeline")).ToHaveAttributeAsync("data-baby", $"{ids[1]}");
        await AtRestAsync(page);
        await visit.LooksRightAsync($"switch-timeline-390-{look}");
        await SwipeAsync(page, on: true);
        await Expect(Here(page)).ToHaveTextAsync("Ash");
        await Expect(page.Locator("#timeline")).ToHaveAttributeAsync("data-baby", $"{ids[2]}");
        await AtRestAsync(page);
        await Expect(page.Locator(".fd-side")).ToHaveTextAsync(["Jay"]);
        await SwipeAsync(page, on: false);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        await AtRestAsync(page);
        // And Back is where they were.
        await page.GoBackAsync();
        await Expect(Here(page)).ToHaveTextAsync("Ash");
        await Expect(Named(page)).ToHaveTextAsync("Ash");
        await AtRestAsync(page);

        foreach (var path in (string[])["more", "medicines", "events", "observations", "foods", "solids", "solids/plan", "charts/intake", "log/feed", "files", "baby", "formula", "sleep"])
        {
            await page.GotoAsync(app.Address + $"feeding/{path}?baby={ids[1]}");
            await Expect(Here(page)).ToHaveTextAsync("Jay");
            await AtRestAsync(page);
            await visit.LooksRightAsync($"switch-{path.Replace('/', '-')}-390-{look}");
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task On_a_wide_screen_theres_the_switcher_and_no_strip(bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 1440, dark);
        var (page, look) = (visit.Page, dark ? "dark" : "light");
        await Expect(page.Locator(".fd-side")).ToBeHiddenAsync();
        await visit.LooksRightAsync($"switch-today-1440-{look}");
        await ChooseAsync(page, "Jay");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{ids[1]}");
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Timeline" }).ClickAsync();
        await Expect(page.Locator("#timeline")).ToHaveAttributeAsync("data-baby", $"{ids[1]}");
        foreach (var path in (string[])["timeline", "more", "medicines", "observations", "foods", "charts/intake", "log/feed", "baby"])
        {
            await page.GotoAsync(app.Address + $"feeding/{path}?baby={ids[1]}");
            await Expect(Here(page)).ToHaveTextAsync("Jay");
            await visit.LooksRightAsync($"switch-{path.Replace('/', '-')}-1440-{look}");
        }

        // The shell's own part of the screen still scrolls, and made narrow the page is at rest where it was: nobody asked to go anywhere.
        await page.GotoAsync(app.Address + $"feeding/more?baby={ids[1]}");
        Assert.True(await page.EvaluateAsync<bool>("() => feedingScrolls().id === 'main'"));
        await page.SetViewportSizeAsync(390, 844);
        await AtRestAsync(page);
        await Task.Delay(900, TestContext.Current.CancellationToken);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        Assert.True(await OffAsync(page) < 2);
    }

    [Theory, InlineData(390), InlineData(1440)]
    public async Task Without_scripts_the_switcher_does_it(int width)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, false, width, false);
        var page = visit.Page;
        await Expect(page.Locator(".fd-strip")).ToHaveCountAsync(0);
        await ChooseAsync(page, "Jay");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{ids[1]}");
        await visit.LooksRightAsync(Named("switch-today", false, width));
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Timeline" }).ClickAsync();
        await Expect(page.Locator("#timeline")).ToHaveAttributeAsync("data-baby", $"{ids[1]}");
    }

    [Fact]
    public async Task Of_two_tabs_the_one_thats_come_back_to_says_whose_it_is()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await Expect(Here(page)).ToHaveTextAsync("Wren");
        var other = await page.Context.NewPageAsync();
        await other.GotoAsync($"{app.Address}feeding/today?baby={ids[1]}");
        await Expect(Here(other)).ToHaveTextAsync("Jay");
        await other.CloseAsync();
        // A page that isn't in front is told when it is again. Playwright's are all in front, so it's said here as the browser says it.
        await page.EvaluateAsync("() => document.dispatchEvent(new Event('visibilitychange'))");
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(Here(page)).ToHaveTextAsync("Wren");
    }

    [Fact]
    public async Task With_one_child_theres_neither()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await ChildrenAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        await Expect(visit.Page.Locator("#main .wrap.fd")).ToHaveCountAsync(1);
        await Expect(visit.Page.Locator(".fd-strip, .kids")).ToHaveCountAsync(0);
        await Expect(visit.Page.Locator("#main")).Not.ToContainTextAsync("Wren");
    }

    [Fact]
    public async Task Whats_typed_is_asked_about_and_never_goes_along()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        var (stay, asked) = (true, new List<string>());
        page.Dialog += async (_, d) => { asked.Add(d.Message); await (stay ? d.DismissAsync() : d.AcceptAsync()); };
        async Task AskedAsync(int times)
        {
            for (var tries = 0; asked.Count < times && tries < 50; tries++) await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.Equal(times, asked.Count);
        }

        await page.GotoAsync(app.Address + "feeding/log/feed?baby=1");
        await AtRestAsync(page);
        // Nothing entered, nothing asked.
        await SwipeAsync(page, on: true);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        Assert.Empty(asked);
        await AtRestAsync(page);
        await SwipeAsync(page, on: false);
        await Expect(Here(page)).ToHaveTextAsync("Wren");
        await AtRestAsync(page);

        await page.GetByLabel("Notes").FillAsync("For Wren only");
        await SwipeAsync(page, on: true);
        await AskedAsync(1);
        Assert.Contains("Jay", asked[0], StringComparison.Ordinal);
        await AtRestAsync(page);
        await Expect(Here(page)).ToHaveTextAsync("Wren");
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("For Wren only");
        Assert.False(await page.Locator(".fd-pane").EvaluateAsync<bool>("p => p.inert"));
        await ChooseAsync(page, "Jay");
        await AskedAsync(2);
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("For Wren only");
        // The one that's already here isn't somewhere to go.
        await ChooseAsync(page, "Wren");
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("For Wren only");
        Assert.Equal(2, asked.Count);

        stay = false;
        await SwipeAsync(page, on: true);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("");
        Assert.Equal($"{ids[1]}", await page.Locator("#main form [name=baby]").First.InputValueAsync());
        Assert.Equal(3, asked.Count);
        await AtRestAsync(page);

        // One that came back with a mistake holds what was typed as its own.
        stay = true;
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).UncheckAsync();
        await page.GetByLabel("Notes").FillAsync("For Jay only");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#main .wrong", new() { HasText = "Choose" }).First).ToBeVisibleAsync();
        await AtRestAsync(page);
        await SwipeAsync(page, on: false);
        await AskedAsync(4);
        await AtRestAsync(page);
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("For Jay only");
        using var api = await app.ApiAsync();
        foreach (var id in ids) Assert.DoesNotContain((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={id}")).Feeds, f => f.Notes.Contains("only", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_sheet_opens_over_the_strip_and_doesnt_switch()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await SwipeAsync(page, on: true);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        await AtRestAsync(page);
        await page.Locator("nav.tabs a.plus").ClickAsync();
        var sheet = page.Locator("dialog.fd-sheet[open]");
        await Expect(sheet).ToContainTextAsync("Jay");
        await Expect(sheet.Locator(".kids")).ToHaveCountAsync(0);
        await visit.LooksRightAsync("switch-sheet-390");
        await sheet.GetByRole(AriaRole.Link, new() { Name = "Feed" }).First.ClickAsync();
        await Expect(sheet.Locator("form [name=baby]").First).ToHaveValueAsync($"{ids[1]}");
        var box = (await sheet.BoundingBoxAsync())!;
        Assert.True(box.X >= 0 && box.Width <= 390 && Math.Abs(box.Y + box.Height - 844) < 2, $"{box.X} {box.Y} {box.Width} {box.Height}");
        await sheet.GetByLabel("Notes").FillAsync("In the sheet");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#said")).ToContainTextAsync("Feed recorded");
        using var api = await app.ApiAsync();
        Assert.Contains((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={ids[1]}")).Feeds, f => f.Notes == "In the sheet");
        await AtRestAsync(page);
    }

    /// <summary>With a finger, as the browser itself makes of it: which part takes a swipe is its own to decide.</summary>
    [Fact]
    public async Task A_finger_on_the_page_swipes_and_on_what_scrolls_sideways_scrolls_that()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await using var hand = await page.Context.NewCDPSessionAsync(page);
        await hand.SendAsync("Emulation.setTouchEmulationEnabled", new() { ["enabled"] = true, ["maxTouchPoints"] = 1 });
        async Task FingerAsync(ILocator on, int across)
        {
            var box = (await on.BoundingBoxAsync())!;
            await DrawAsync(Math.Clamp(box.X + box.Width / 2, 60, 330), box.Y + Math.Min(box.Height, 60) / 2, across, 0);
        }

        async Task DrawAsync(double x, double y, int across, int down)
        {
            await TouchAsync("touchStart", [new { x, y }]);
            for (var n = 1; n <= 20; n++)
            {
                await TouchAsync("touchMove", [new { x = x + across * n / 20.0, y = y + down * n / 20.0 }]);
                await Task.Delay(16, TestContext.Current.CancellationToken);
            }

            await TouchAsync("touchEnd", []);
        }

        Task TouchAsync(string type, object[] at) => hand.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = type, ["touchPoints"] = at });

        // Up and down is up and down.
        await page.GotoAsync(app.Address + "feeding/more?baby=1");
        await AtRestAsync(page);
        await DrawAsync(195, 650, 0, -300);
        await page.WaitForFunctionAsync("() => feedingScrolls().scrollTop > 100", null, new() { Timeout = 5000 });
        await AtRestAsync(page);
        await Expect(Here(page)).ToHaveTextAsync("Wren");

        // What scrolls sideways keeps its own swipe, to its end and past it.
        foreach (var (at, what) in new[] { ("observations?", "nav.seg.run"), ("charts/intake?", "#live-figures") })
        {
            await page.GotoAsync($"{app.Address}feeding/{at}baby=1");
            await AtRestAsync(page);
            var over = page.Locator("#main " + what);
            Assert.True(await over.EvaluateAsync<bool>("o => { for (let d = o.closest('details'); d; d = d.parentElement.closest('details')) d.open = true; o.firstElementChild.style.minWidth = '700px'; o.scrollIntoView({ block: 'center' }); return o.scrollWidth > o.clientWidth + 20; }"), what);
            for (var n = 0; n < 3; n++) await FingerAsync(over, -250);
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.True(await over.EvaluateAsync<double>("o => o.scrollLeft") > 20, what);
            await AtRestAsync(page);
            await Expect(Here(page)).ToHaveTextAsync("Wren");
        }

        await page.GotoAsync(app.Address + "feeding/charts/intake?baby=1");
        await AtRestAsync(page);
        await FingerAsync(page.Locator("#chart .plot .area").First, -250);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        await Expect(Here(page)).ToHaveTextAsync("Wren");

        // A little one comes back, and a real one goes.
        await FingerAsync(page.Locator("#main h1"), -30);
        await AtRestAsync(page);
        await Expect(Here(page)).ToHaveTextAsync("Wren");
        await FingerAsync(page.Locator("#main h1"), -250);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        await AtRestAsync(page);
    }

    /// <summary>As when a browser brings a field into view: nobody asked to go anywhere.</summary>
    [Fact]
    public async Task A_jump_to_the_side_isnt_a_swipe()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var ids = await ChildrenAsync(app, "Jay");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + $"feeding/log/feed?baby={ids[1]}");
        await AtRestAsync(page);
        await page.Locator(".fd-strip").EvaluateAsync("s => s.scrollTo({ left: 0, behavior: 'instant' })");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        await AtRestAsync(page);
        await Expect(Here(page)).ToHaveTextAsync("Jay");
        // And a swipe after it is one still.
        await SwipeAsync(page, on: false);
        await Expect(Here(page)).ToHaveTextAsync("Wren");
    }

    [Fact]
    public async Task What_sticks_still_sticks_in_the_strip()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await ChildrenAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        var alone = await TopAsync();
        using (var api = await app.ApiAsync()) await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() });
        Assert.InRange(alone, -10, 10);
        Assert.Equal(alone, await TopAsync());
        await AtRestAsync(page);

        async Task<double> TopAsync()
        {
            await page.GotoAsync(app.Address + "feeding/formula");
            await Expect(page.Locator("#tried")).ToHaveCountAsync(1);
            await page.EvaluateAsync("() => { document.querySelector('#settings').style.minHeight = '1500px'; feedingScrolls().scrollTo(0, feedingScrolls().scrollTop + document.querySelector('#tried').getBoundingClientRect().top + 200); }");
            return Math.Round((await page.Locator("#tried").BoundingBoxAsync())!.Y - (await page.Locator("#main").BoundingBoxAsync())!.Y);
        }
    }
}
