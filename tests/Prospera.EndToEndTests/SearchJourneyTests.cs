using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Searching from the bar on a phone and from the field at the top on a desktop, with what is typed in no address.</summary>
public sealed class SearchJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task On_a_phone_results_come_as_typed_and_back_keeps_them()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(phone: true);
        var addresses = new ConcurrentQueue<string>();
        var asked = new ConcurrentQueue<string>();
        page.Request += (_, r) =>
        {
            addresses.Enqueue(r.Url);
            if (r.Headers.ContainsKey("x-prospera-page")) asked.Enqueue(new Uri(r.Url).AbsolutePath);
        };
        // The tabs are fetched ahead once a page is left alone.
        await page.GotoAsync(scene.Host.BaseUrl + "/");
        await page.GetByRole(AriaRole.Link, new() { Name = "Search", Exact = true }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Search");
        await page.EvaluateAsync("window.kept = 1");
        for (var i = 0; i < 100 && !asked.Contains("/accounts"); i++) await page.WaitForTimeoutAsync(100);
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await page.Locator("#search-q").PressSequentiallyAsync("grocer", new() { Delay = 30 });
        await Expect(page.Locator("#search-status")).ToHaveTextAsync(new Regex("results"));
        var first = page.Locator("#found-transactions ~ ul a").First;
        await Expect(first).ToContainTextAsync("Corner Grocer");

        // A search only asks, so what was fetched ahead is still shown.
        asked.Clear();
        await page.Locator(".nav-list a[href='/accounts']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        Assert.DoesNotContain("/accounts", asked);

        await page.GoBackAsync();
        await Expect(page.Locator("#search-q")).ToHaveValueAsync("grocer");

        // A transaction opens over the results, which are there as they were after Back and after Close.
        foreach (var back in new[] { true, false })
        {
            await first.ClickAsync();
            await Expect(page.Locator("#over[open] #panel h1")).ToHaveTextAsync("Corner Grocer");
            await Expect(page).ToHaveURLAsync(new Regex("/transactions/[0-9a-f-]{36}$"));
            await Expect(page.Locator("#app h1")).ToHaveTextAsync("Search");
            if (back) await page.GoBackAsync();
            else await page.Locator("#over [data-panel-close]").ClickAsync();
            await Expect(page.Locator("#over[open]")).ToHaveCountAsync(0);
            await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/search");
            await Expect(page.Locator("#search-q")).ToHaveValueAsync("grocer");
            await Expect(first).ToBeFocusedAsync();
        }

        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept"));
        Assert.DoesNotContain(addresses, a => a.Contains("grocer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task On_a_desktop_slash_goes_to_the_top_field_and_arrows_to_the_results()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync();
        var addresses = new ConcurrentQueue<string>();
        page.Request += (_, r) => addresses.Enqueue(r.Url);
        await page.GotoAsync(scene.Host.BaseUrl + "/accounts");

        await page.Keyboard.PressAsync("/");
        await Expect(page.Locator("#top-q")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("power company");
        await page.Keyboard.PressAsync("Enter");

        await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/search");
        await Expect(page.Locator("#search-q")).ToHaveValueAsync("power company");
        await Expect(page.Locator("#found-transactions")).ToContainTextAsync("(4)");
        await page.Locator("#search-q").FocusAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await Expect(page.Locator("#search-results a").First).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ArrowUp");
        await Expect(page.Locator("#search-q")).ToBeFocusedAsync();
        // There is one field on the search page, and it isn't in the navigation on any other.
        await Expect(page.Locator("#top-q")).ToBeHiddenAsync();
        await Expect(page.Locator("nav input")).ToHaveCountAsync(0);
        // Typing a slash in a field is only that.
        await page.Keyboard.PressAsync("/");
        await Expect(page.Locator("#search-q")).ToHaveValueAsync(new Regex("/"));
        Assert.DoesNotContain(addresses, a => a.Contains("company", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_script_enter_shows_the_results(bool phone)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript: false, phone);
        if (phone)
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Search", Exact = true }).ClickAsync();
            await page.Locator("#search-q").FillAsync("grocer");
            await page.Locator("#search-q").PressAsync("Enter");
        }
        else
        {
            await page.Locator("#top-q").FillAsync("grocer");
            await page.Locator("#top-q").PressAsync("Enter");
        }

        await Expect(page.Locator("#found-transactions")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new Regex("^See all") }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");
        await Expect(page.Locator("#main")).ToContainTextAsync("a search for “grocer”");
    }
}
