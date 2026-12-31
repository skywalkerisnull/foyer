using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Mise in the shell: its tabs and their counts, the Kitchen page, and what a failed change says.</summary>
[Collection(E2eCollection.Name)]
public partial class ShellJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task A_child_sees_no_roast_guides()
    {
        var page = await fixture.SignInAsync("child-ella");
        await page.GotoAsync(fixture.BaseUrl + "/mise/more");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Household" }).GetByRole(AriaRole.Link, new() { Name = "Freezer" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Roast guides" })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Shopping_count_shows_whats_left_to_buy()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        var before = await ToBuyAsync(page);

        var tag = Guid.NewGuid().ToString("N")[..6];
        var title = $"Count pie {tag}";
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "4");
        await page.FillAsync("#ingredients", $"200 g flour{tag}\n2 apples{tag}");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);

        var today = PlanUi.Today();
        await PlanUi.PlanAsync(page, fixture.BaseUrl, today, "recipe", title);
        await Expect(page.Locator(".tonight", new() { HasText = title })).ToHaveCountAsync(1);

        try
        {
            await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
            Assert.Equal(before + 2, await ToBuyAsync(page));
            await Expect(Nav.MainNav(page, "Shopping")).ToContainTextAsync("to buy");
        }
        finally
        {
            // Take it off the plan so other tests' lists for this week are unaffected.
            await PlanUi.RemoveAsync(page, fixture.BaseUrl, today, title);
        }
    }

    [Theory]
    [InlineData(1272, 785)]
    [InlineData(390, 844)]
    public async Task Every_place_on_the_kitchen_page_has_its_own_colour(int width, int height)
    {
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await page.GotoAsync(fixture.BaseUrl + "/mise/more");

        var colours = await page.EvaluateAsync<string[]>("[...document.querySelectorAll('main .mag')].map(m => getComputedStyle(m).backgroundColor)");
        // The seven places, and Notifications.
        Assert.Equal(8, colours.Length);
        Assert.Equal(8, colours.Distinct().Count());
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_change_that_fails_says_so()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(fixture.BaseUrl + "/mise/pantry");
        var toast = page.Locator("#said");
        await Expect(toast).ToBeHiddenAsync();
        var item = $"Errorberry {Guid.NewGuid():N}"[..18];

        // The server answers with an error: the toast says so, and nothing is added.
        await page.RouteAsync(fixture.BaseUrl + "/mise/pantry", route =>
            route.Request.Method == "POST" ? route.FulfillAsync(new() { Status = 500, Body = "", Headers = new Dictionary<string, string> { ["X-Foyer"] = "test" } }) : route.ContinueAsync());
        await page.FillAsync("#pt-name", item);
        await page.ClickAsync("button:has-text('Add')");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToHaveTextAsync("That didn't save. Check your connection, then try again.");
        await Expect(toast).ToHaveAttributeAsync("role", "status");
        // Something the page asks for by itself doesn't take it away again.
        await page.EvaluateAsync("async () => { await htmx.ajax('GET', '/attention/count', { target: document.createElement('div'), swap: 'none' }); }");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/mise/pantry");
        await Expect(page.Locator(".pantry-item", new() { HasText = item })).ToHaveCountAsync(0);

        // A tap dismisses it. With no answer at all (the Wi-Fi dropped) a pantry change is kept to send later, so no toast.
        await toast.ClickAsync();
        await Expect(toast).ToBeHiddenAsync();
        await page.UnrouteAllAsync();
        await page.RouteAsync(fixture.BaseUrl + "/mise/pantry", route =>
            route.Request.Method == "POST" ? route.AbortAsync() : route.ContinueAsync());
        await page.ClickAsync("button:has-text('Add')");
        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");
        await Expect(toast).ToBeHiddenAsync();
        await page.EvaluateAsync("localStorage.clear()");

        // Something that can't wait (a shared kitchen timer) shows it again.
        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        await page.RouteAsync(fixture.BaseUrl + "/mise/cook/timers", route => route.AbortAsync());
        await page.EvaluateAsync("document.getElementById('timer-label').value = 'Pasta'; document.getElementById('timer-label').form.requestSubmit()");
        await Expect(toast).ToBeVisibleAsync();
        await Expect(toast).ToHaveTextAsync("That didn't save. Check your connection, then try again.");
    }

    [Fact]
    public async Task The_shell_fits_a_320px_phone()
    {
        var page = await fixture.SignInAsync("aubrey", width: 320, height: 640);
        foreach (var path in new[] { "/mise/more", "/mise/plan" })
        {
            await page.GotoAsync(fixture.BaseUrl + path);
            await Expect(page.Locator(".tabs")).ToBeVisibleAsync();
            var scrollWidth = await page.EvaluateAsync<int>("Math.max(document.documentElement.scrollWidth, document.querySelector('main').scrollWidth)");
            var culprits = await page.EvaluateAsync<string>("[...document.querySelectorAll('body *')].filter(e=>e.getBoundingClientRect().right>320.5).slice(0,12).map(e=>e.tagName+'.'+e.className+' r='+Math.round(e.getBoundingClientRect().right)+' t='+(e.textContent||'').trim().slice(0,60)).join(' || ')");
            Assert.True(scrollWidth <= 320, $"{path} scrolls sideways: {scrollWidth}px wide past the edge: {culprits}");

            foreach (var tab in await page.Locator(".tabs .tab").AllAsync())
            {
                var box = await tab.BoundingBoxAsync();
                Assert.NotNull(box);
                Assert.True(box.Height >= 44, $"{path}: a tab is {box.Height}px tall");
            }
        }
    }

    [Fact]
    public async Task The_shell_fits_a_320px_phone_with_a_meal_planned()
    {
        var page = await fixture.SignInAsync("aubrey", width: 320, height: 640);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var title = $"Slow-cooked lamb shoulder with rosemary and garlic {tag}";
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "4");
        await page.FillAsync("#ingredients", $"200 g flour{tag}\n2 apples{tag}");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);

        var today = PlanUi.Today();
        await PlanUi.PlanAsync(page, fixture.BaseUrl, today, "recipe", title);
        try
        {
            await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
            await Expect(page.Locator(".tabs b")).ToBeVisibleAsync();
            var scrollWidth = await page.EvaluateAsync<int>("Math.max(document.documentElement.scrollWidth, document.querySelector('main').scrollWidth)");
            var culprits = await page.EvaluateAsync<string>("[...document.querySelectorAll('body *')].filter(e=>e.getBoundingClientRect().right>320.5).slice(0,12).map(e=>e.tagName+'.'+e.className+' r='+Math.round(e.getBoundingClientRect().right)+' t='+(e.textContent||'').trim().slice(0,60)).join(' || ')");
            Assert.True(scrollWidth <= 320, $"/mise/plan scrolls sideways: {scrollWidth}px wide past the edge: {culprits}");
            await Expect(page.Locator(".tabs .tab")).ToHaveTextAsync(TabLabels);
        }
        finally
        {
            await PlanUi.RemoveAsync(page, fixture.BaseUrl, today, title);
        }
    }

    /// <summary>The phone tabs; Shopping may carry its to-buy count, depending on what other tests planned.</summary>
    private static readonly Regex[] TabLabels =
        [new("^Plan$"), new("^Recipes$"), new("^Cook$"), new(@"^Shopping(\d+ to buy)?$"), new("^Kitchen$")];

    /// <summary>The count on the Shopping tab, or 0 when it shows none.</summary>
    private static async Task<int> ToBuyAsync(IPage page)
    {
        // The count comes just after the page.
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var count = Nav.MainNav(page, "Shopping").Locator("b");
        if (await count.CountAsync() == 0) return 0;
        var match = Digits().Match(await count.TextContentAsync() ?? "");
        Assert.True(match.Success, "The shopping count has no number");
        return int.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
