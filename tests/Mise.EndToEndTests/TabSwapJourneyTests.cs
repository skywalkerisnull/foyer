using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>The tab bar swaps a page in place (MainLayout's hx-boost), and falls back to an ordinary load when Mise doesn't answer.</summary>
[Collection(E2eCollection.Name)]
public class TabSwapJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task A_tab_is_swapped_in_without_loading_the_page_again()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await page.EvaluateAsync("window.kept = 1");
        var tabs = page.Locator("nav.tabs");

        // What's on the Cook tab is another for each page.
        var cook = tabs.Locator("a[href='/mise/cook'] svg");
        var before = await cook.InnerHTMLAsync();
        Assert.NotEmpty(before);
        await tabs.GetByRole(AriaRole.Link, new() { Name = "Recipes" }).ClickAsync();
        await page.WaitForURLAsync("**/recipes");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Recipes");
        Assert.NotEqual(before, await cook.InnerHTMLAsync());
        await Expect(page.Locator("h1")).ToHaveTextAsync("Recipes");
        await Expect(page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex("^Recipes"));
        await Expect(tabs.Locator("a[href='/mise/recipes']")).ToHaveAttributeAsync("aria-current", "page");
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));

        // The Cook tab's timers go live, though the page came without the SignalR client.
        await tabs.GetByRole(AriaRole.Link, new() { Name = "Cook" }).ClickAsync();
        await page.WaitForURLAsync("**/cook");
        await Expect(page.Locator("#kitchen-timers")).ToBeVisibleAsync();
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-kitchen-watching", "true");
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));

        await page.GoBackAsync();
        await page.WaitForURLAsync("**/recipes");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Recipes");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_tab_that_gets_no_answer_loads_the_ordinary_way()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await page.EvaluateAsync("window.kept = 1");
        await page.RouteAsync("**/shopping", route => route.Request.Headers.ContainsKey("hx-request") ? route.AbortAsync() : route.ContinueAsync());

        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Shopping" }).ClickAsync();
        await page.WaitForURLAsync("**/shopping");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Shopping");
        Assert.True(await page.EvaluateAsync<bool>("window.kept === undefined"));
        await Expect(page.Locator("#said")).ToBeHiddenAsync();
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Tabs_fetched_ahead_show_without_asking_again_until_something_changes()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Request += (_, r) => { if (r.Method == "GET" && r.Headers.ContainsKey("hx-request")) asked.Enqueue(new Uri(r.Url).AbsolutePath); };
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await page.EvaluateAsync("window.kept = 1");
        // Left alone for a moment, the other tabs are fetched.
        for (var i = 0; i < 100 && !(asked.Contains("/mise/recipes") && asked.Contains("/mise/shopping")); i++) await page.WaitForTimeoutAsync(50);
        Assert.Contains("/mise/recipes", asked);
        Assert.DoesNotContain("/mise/plan", asked);
        await page.WaitForTimeoutAsync(300);
        asked.Clear();

        var tabs = page.Locator("nav.tabs");
        await tabs.GetByRole(AriaRole.Link, new() { Name = "Recipes" }).ClickAsync();
        await page.WaitForURLAsync("**/recipes");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Recipes");
        Assert.EndsWith("/mise/recipes", page.Url, StringComparison.Ordinal);
        await Expect(page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex("^Recipes"));
        Assert.DoesNotContain("/mise/recipes", asked);
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));

        // A change made here: what was fetched before it isn't shown.
        for (var i = 0; i < 100 && !asked.Contains("/mise/shopping"); i++) await page.WaitForTimeoutAsync(50);
        await page.EvaluateAsync("htmx.ajax('POST', '/nothing-here', { target: '#offline-bar', swap: 'none' })");
        await page.WaitForTimeoutAsync(300);
        asked.Clear();
        await tabs.GetByRole(AriaRole.Link, new() { Name = "Shopping" }).ClickAsync();
        await page.WaitForURLAsync("**/shopping");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Shopping");
        Assert.Contains("/mise/shopping", asked);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Links_within_a_page_swap_in_too_and_mores_list_is_fetched_ahead()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Request += (_, r) => { if (r.Method == "GET" && r.Headers.ContainsKey("hx-request")) asked.Enqueue(new Uri(r.Url).AbsolutePath); };
        await page.GotoAsync(fixture.BaseUrl + "/mise/more");
        await page.EvaluateAsync("window.kept = 1");
        for (var i = 0; i < 100 && !asked.Contains("/mise/people"); i++) await page.WaitForTimeoutAsync(50);
        Assert.Contains("/mise/people", asked);
        await page.WaitForTimeoutAsync(300);
        asked.Clear();

        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "People" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("People");
        Assert.EndsWith("/mise/people", page.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("/mise/people", asked);
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));

        // A link to a page of another layout loads it the ordinary way.
        await page.EvaluateAsync("""
            const a = document.createElement('a'); a.href = '/mise/cook/sessions/00000000-0000-0000-0000-000000000000'; a.id = 'elsewhere'; a.textContent = 'Elsewhere';
            document.querySelector('main').append(a);
            """);
        await page.Locator("#elsewhere").ClickAsync();
        await page.WaitForURLAsync("**/cook/sessions/**");
        Assert.True(await page.EvaluateAsync<bool>("window.kept === undefined"));
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_pages_buttons_sit_above_the_tab_bar_whatever_the_home_indicator_takes()
    {
        // A short screen, so the page scrolls and the buttons stick above the tab bar rather than sit where the page ends.
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 420);
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", $"Buttons {Guid.NewGuid():N}");
        await page.FillAsync("#ingredients", string.Join("\n", Enumerable.Range(1, 12).Select(n => $"{n} cups flour")));
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator(".actionbar.only-phone")).ToBeVisibleAsync();
        foreach (var indicator in new[] { 0, 34 })
        {
            // Installed on an iPhone, the tab bar grows by the home indicator's height.
            await page.EvaluateAsync($"document.querySelector('nav.tabs').style.paddingBottom = '{indicator + 6}px'");
            await page.EvaluateAsync("document.querySelector('main').scrollTo(0, 0)");
            Assert.True(await page.EvaluateAsync<bool>("(m => m.scrollHeight > m.clientHeight + 200)(document.querySelector('main'))"));
            var gap = await page.EvaluateAsync<double>(
                "document.querySelector('nav.tabs').getBoundingClientRect().top - document.querySelector('.actionbar.only-phone').getBoundingClientRect().bottom");
            Assert.True(gap >= -0.5, $"with a {indicator}px home indicator the buttons go {-gap}px behind the tab bar");
        }

        // Its title is one long word: on the narrowest phone the recipe list still doesn't scroll sideways.
        await page.SetViewportSizeAsync(320, 640);
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes");
        Assert.True(await page.EvaluateAsync<int>("Math.max(document.documentElement.scrollWidth, document.querySelector('main').scrollWidth)") <= 320, "/mise/recipes scrolls sideways with a long title");

        await page.Context.CloseAsync();
    }
}
