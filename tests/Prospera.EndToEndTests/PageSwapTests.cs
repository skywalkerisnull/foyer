using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Links and filters swap a page in place (js/pages.js), and load it the ordinary way when that can't be done.</summary>
public class PageSwapTests(E2eFixture fixture)
{
    private readonly string name = "alex-" + new string(Random.Shared.GetItems("abcdefghijklmnopqrstuvwxyz".AsSpan(), 10));

    [Fact]
    public async Task Tabs_links_filters_and_back_all_swap_in_place()
    {
        var page = await PhoneAsync("/week");

        await Tab(page, "/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await Expect(page).ToHaveTitleAsync(new Regex("^Accounts"));
        await Expect(Tab(page, "/accounts")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(Tab(page, "/week")).Not.ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.Locator("#main")).ToBeFocusedAsync();

        await page.Locator(".tabs a[href='/loans']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Loans");
        await Expect(page.Locator(".tabs a[href='/loans']")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(Tab(page, "/accounts")).ToHaveAttributeAsync("aria-current", "page");

        await page.ClickAsync("[popovertarget=you]");
        await page.Locator("#you a[href='/people']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("People");
        await Expect(page.Locator("#you")).ToBeHiddenAsync();

        await Tab(page, "/transactions").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");
        // No filters show until there are transactions, so this stands in for them.
        await page.EvaluateAsync("""
            const form = document.createElement('form');
            form.action = '/transactions';
            form.innerHTML = '<input name="q" value="corner store">';
            document.querySelector('main').append(form);
            form.requestSubmit();
            """);
        await page.WaitForURLAsync("**/transactions?*");
        await page.GoBackAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/transactions");
        await page.GoBackAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("People");
        await page.GoForwardAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");

        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task Going_back_returns_to_where_the_page_was()
    {
        var page = await PhoneAsync("/week", height: 300);
        await page.EvaluateAsync("window.scrollTo(0, 120)");
        await Tab(page, "/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.round(scrollY)"));

        await page.GoBackAsync();
        await Expect(page.Locator("h1")).Not.ToHaveTextAsync("Accounts");

        await UntilAsync(page, "Math.round(scrollY) === 120");
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task Tabs_fetched_ahead_show_without_asking_again_until_something_changes()
    {
        var page = await PhoneAsync("/week", go: false);
        var asked = new ConcurrentQueue<string>();
        page.Request += (_, r) => { if (r.Headers.ContainsKey("x-prospera-page")) asked.Enqueue(new Uri(r.Url).AbsolutePath); };
        await page.GotoAsync(fixture.BaseUrl + "/week");
        await page.EvaluateAsync("window.kept = 1");
        await UntilAsync(page, () => asked.Contains("/transactions"));
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        Assert.Equal(["/", "/accounts", "/transactions"], asked.Order());
        asked.Clear();

        await Tab(page, "/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        Assert.DoesNotContain("/accounts", asked);

        // A change made here: what was fetched before it isn't shown.
        await page.EvaluateAsync("htmx.ajax('POST', '/nothing-here', { swap: 'none' })");
        await page.WaitForTimeoutAsync(200);
        asked.Clear();
        await Tab(page, "/transactions").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");
        Assert.Contains("/transactions", asked);
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Theory]
    [InlineData("no answer")]
    [InlineData("no session")]
    [InlineData("a newer version")]
    public async Task Anything_but_a_good_page_loads_the_ordinary_way(string problem)
    {
        var page = await PhoneAsync("/week");
        await page.RouteAsync("**/accounts", async route =>
        {
            if (!route.Request.Headers.ContainsKey("x-prospera-page")) await route.ContinueAsync();
            else if (problem == "no answer") await route.AbortAsync();
            else if (problem == "no session") await route.FulfillAsync(new() { Status = 401 });
            else
            {
                var answer = await route.FetchAsync();
                await route.FulfillAsync(new() { Response = answer, Body = (await answer.TextAsync()).Replace("app.css?v=", "app.css?v=0", StringComparison.Ordinal) });
            }
        });

        await Tab(page, "/accounts").ClickAsync();

        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await UntilAsync(page, "window.kept === undefined");
        Assert.EndsWith("/accounts", page.Url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    public async Task A_page_asked_for_during_a_save_waits_for_it_and_a_failed_save_is_said(int status)
    {
        var page = await PhoneAsync("/people");
        var answered = false;
        var early = false;
        await page.RouteAsync("**/slow-save", async route =>
        {
            await Task.Delay(700);
            answered = true;
            await route.FulfillAsync(new() { Status = status, ContentType = "text/html", Body = "" });
        });
        page.Request += (_, r) => { if (!answered && r.Url.EndsWith("/accounts", StringComparison.Ordinal)) early = true; };
        await page.EvaluateAsync("htmx.ajax('POST', '/slow-save', { source: document.querySelector('main h1'), swap: 'none' }).catch(() => {}), undefined");

        // Pressed by script: a finger landing would fetch it at once, to be thrown away by the save.
        await page.EvaluateAsync("document.querySelector(\".nav-list a[href='/accounts']\").click()");

        if (status == 200)
        {
            await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        }
        else
        {
            await Expect(page.Locator("#request-failed")).ToBeVisibleAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("People");
            await Expect(Tab(page, "/accounts")).Not.ToHaveAttributeAsync("aria-current", "page");
        }

        Assert.False(early);
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task A_page_pressed_during_an_ordinary_post_takes_its_place()
    {
        var page = await PhoneAsync("/people");
        await page.RouteAsync("**/slow-post", async route => { await Task.Delay(1500); try { await route.FulfillAsync(new() { ContentType = "text/html", Body = "<h1>Too late</h1>" }); } catch (PlaywrightException) { /* no longer wanted */ } });
        await page.EvaluateAsync("""
            const form = document.createElement('form');
            form.method = 'post';
            form.action = '/slow-post';
            document.querySelector('main').append(form);
            // Both from one script, on timers: the browser driver holds back its next call while a page is on its way.
            setTimeout(() => form.requestSubmit(), 50);
            setTimeout(() => document.querySelector(".nav-list a[href='/accounts']").click(), 400);
            """);

        await page.WaitForURLAsync("**/accounts");
        await page.WaitForTimeoutAsync(1700);
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
    }

    [Fact]
    public async Task A_slow_page_shows_what_was_pressed_at_once_and_fades_the_old_one()
    {
        var page = await PhoneAsync("/people");
        await page.RouteAsync("**/accounts", async route => { await Task.Delay(1500); await route.ContinueAsync(); });

        await Tab(page, "/accounts").ClickAsync();

        await Expect(Tab(page, "/accounts")).ToHaveAttributeAsync("aria-current", "page", new() { Timeout = 400 });
        await Expect(page.Locator("html")).ToHaveClassAsync("is-loading");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await Expect(page.Locator("html")).Not.ToHaveClassAsync("is-loading");
    }

    [Fact]
    public async Task A_link_to_part_of_a_page_starts_there()
    {
        var page = await PhoneAsync("/people");
        await page.EvaluateAsync("""
            const a = document.createElement('a'); a.href = '/profile#theme'; a.textContent = 'Theme';
            document.querySelector('main').append(a);
            a.click();
            """);

        await Expect(page.Locator("#theme")).ToBeFocusedAsync();
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task Going_back_to_a_refused_form_opens_its_page_without_sending_it_again()
    {
        var page = await PhoneAsync("/people");
        await page.EvaluateAsync("location.assign(document.querySelector('main a[href$=\"/rename\"]').href)");
        await page.WaitForURLAsync("**/rename");
        var posts = 0;
        page.Request += (_, r) => { if (r.Method == "POST") posts++; };
        // Without htmx, so that the browser itself shows the answer, at the form's address.
        await page.EvaluateAsync("""
            const form = document.querySelector('form[action*="/rename"]');
            form.querySelector('[name=display_name]').value = '';
            HTMLFormElement.prototype.submit.call(form);
            """);
        await Expect(page.Locator(".field-error")).ToBeVisibleAsync();
        await Tab(page, "/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");

        await page.GoBackAsync();

        await Expect(page.Locator("h1")).ToContainTextAsync("Rename");
        await Expect(page.Locator(".field-error")).ToHaveCountAsync(0);
        Assert.Equal(1, posts);
    }

    private async Task<IPage> PhoneAsync(string path, int height = 844, bool go = true)
    {
        var page = await fixture.SignInAsync(name, width: 390, height: height);
        if (!go) return page;
        await page.GotoAsync(fixture.BaseUrl + path);
        await page.EvaluateAsync("window.kept = 1");
        return page;
    }

    private static ILocator Tab(IPage page, string href) => page.Locator($".nav > .nav-list > li > a[href='{href}']").First;

    private static Task<bool> IsSameDocumentAsync(IPage page) => page.EvaluateAsync<bool>("window.kept === 1");

    // Not WaitForFunction, which the Content-Security-Policy refuses.
    private static async Task UntilAsync(IPage page, string script)
    {
        for (var i = 0; i < 100 && !await page.EvaluateAsync<bool>(script); i++) await page.WaitForTimeoutAsync(50);
        Assert.True(await page.EvaluateAsync<bool>(script), script);
    }

    private static async Task UntilAsync(IPage page, Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await page.WaitForTimeoutAsync(50);
        Assert.True(done());
    }
}
