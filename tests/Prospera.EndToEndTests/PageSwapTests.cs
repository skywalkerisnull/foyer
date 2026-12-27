using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Links are the shell's (js/foyer.js); filters, going back and a link pressed during a save are Prospera's (js/pages.js). All swap a page in place, and load it the ordinary way when that can't be done.</summary>
public class PageSwapTests(E2eFixture fixture)
{
    private readonly string name = "alex-" + new string(Random.Shared.GetItems("abcdefghijklmnopqrstuvwxyz".AsSpan(), 10));

    [Fact]
    public async Task Tabs_links_filters_and_back_all_swap_in_place()
    {
        var page = await PhoneAsync("/prospera/week");

        await Tab(page, "/prospera/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await Expect(page).ToHaveTitleAsync(new Regex("^Accounts"));
        await Expect(Tab(page, "/prospera/accounts")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(Tab(page, "/prospera/week")).Not.ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.Locator("#main")).ToBeFocusedAsync();

        await page.Locator(".subtabs a[href='/prospera/loans']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Loans");
        await Expect(page.Locator(".subtabs a[href='/prospera/loans']")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(Tab(page, "/prospera/accounts")).ToHaveAttributeAsync("aria-current", "page");

        await Tab(page, "/prospera/overview").ClickAsync();
        await page.Locator(".subtabs a[href='/prospera/people']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("People");
        // On a phone the tabs are wider than the window, and the one shown is brought into it.
        await Expect(page.Locator(".subtabs [aria-current]")).ToBeInViewportAsync(new() { Ratio = 1 });

        await Tab(page, "/prospera/transactions").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");
        // No filters show until there are transactions, so this stands in for them.
        await page.EvaluateAsync("""
            const form = document.createElement('form');
            form.action = '/prospera/transactions';
            form.innerHTML = '<input name="q" value="corner store">';
            document.querySelector('main').append(form);
            form.requestSubmit();
            """);
        await page.WaitForURLAsync("**/transactions?*");
        await page.GoBackAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/transactions");
        await page.GoBackAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("People");
        await page.GoForwardAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");

        Assert.True(await IsSameDocumentAsync(page));
        // What the shell's switcher comes back to is known by the page it has.
        Assert.Equal("/prospera/transactions", await page.EvaluateAsync<string>("localStorage.getItem('foyer.last.prospera')"));
    }

    /// <summary>A phone gives a tick no focus, so the shell goes by what was changed. Once the ticks are used the new build is taken up.</summary>
    [Fact]
    public async Task Ticked_transactions_are_kept_when_there_is_a_new_build()
    {
        await using var scene = await Scene.StartAsync(fixture);
        foreach (var shop in (string[])["Corner store", "Night market"]) await scene.SpendAsync(new(2026, 12, 20), -1_250, shop, "");
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transactions");
        var ticks = page.Locator("input[name=ids]");
        for (var i = 0; i < 2; i++) await ticks.Nth(i).CheckAsync();
        await page.EvaluateAsync("() => { window.kept = 1; document.activeElement?.blur(); foyer.newest('another-build'); }");

        await Expect(page.Locator("#update-bar")).ToBeVisibleAsync();
        await Task.Delay(5000, TestContext.Current.CancellationToken); // it looks every two seconds
        Assert.True(await IsSameDocumentAsync(page));
        await Expect(page.Locator("input[name=ids]:checked")).ToHaveCountAsync(2);

        await page.Locator("#bulk [name=category_id]").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await page.Locator("#bulk button[type=submit]").First.ClickAsync();
        await UntilAsync(page, "document.readyState === 'complete' && window.kept !== 1");
        await Expect(page.Locator("input[name=ids]:checked")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Going_back_returns_to_where_the_page_was()
    {
        var page = await PhoneAsync("/prospera/week", height: 300);
        await page.EvaluateAsync("document.getElementById('main').scrollTo(0, 120)");
        await Tab(page, "/prospera/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.round(document.getElementById('main').scrollTop)"));

        await page.GoBackAsync();
        await Expect(page.Locator("h1")).Not.ToHaveTextAsync("Accounts");

        await UntilAsync(page, "Math.round(document.getElementById('main').scrollTop) === 120");
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Theory]
    [InlineData("no answer")]
    [InlineData("no session")]
    [InlineData("a newer version")]
    public async Task Anything_but_a_good_page_loads_the_ordinary_way(string problem)
    {
        var page = await PhoneAsync("/prospera/accounts");
        await Tab(page, "/prospera/week").ClickAsync();
        await Expect(page.Locator("h1")).Not.ToHaveTextAsync("Accounts");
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

        await page.GoBackAsync();

        await UntilAsync(page, "window.kept === undefined");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        Assert.EndsWith("/prospera/accounts", page.Url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    public async Task A_page_asked_for_during_a_save_waits_for_it_and_a_failed_save_is_said(int status)
    {
        var page = await PhoneAsync("/prospera/people");
        var answered = false;
        var early = false;
        await page.RouteAsync("**/slow-save", async route =>
        {
            await Task.Delay(700);
            answered = true;
            await route.FulfillAsync(new() { Status = status, ContentType = "text/html", Body = "", Headers = new Dictionary<string, string> { ["X-Foyer"] = "a build" } });
        });
        page.Request += (_, r) => { if (!answered && r.Url.EndsWith("/prospera/accounts", StringComparison.Ordinal)) early = true; };
        await page.EvaluateAsync("htmx.ajax('POST', '/slow-save', { source: document.querySelector('main h1'), swap: 'none' }).catch(() => {}), undefined");

        // Pressed by script: a finger landing would fetch it at once, to be thrown away by the save.
        await page.EvaluateAsync("document.querySelector(\"nav.tabs a[href='/prospera/accounts']\").click()");

        if (status == 200)
        {
            await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        }
        else
        {
            await Expect(page.Locator("#request-failed")).ToBeVisibleAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("People");
            await Expect(Tab(page, "/prospera/accounts")).Not.ToHaveAttributeAsync("aria-current", "page");
        }

        Assert.False(early);
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task A_page_pressed_during_an_ordinary_post_takes_its_place()
    {
        var page = await PhoneAsync("/prospera/people");
        await page.RouteAsync("**/slow-post", async route => { await Task.Delay(1500); try { await route.FulfillAsync(new() { ContentType = "text/html", Body = "<h1>Too late</h1>" }); } catch (PlaywrightException) { /* no longer wanted */ } });
        await page.EvaluateAsync("""
            const form = document.createElement('form');
            form.method = 'post';
            form.action = '/slow-post';
            document.querySelector('main').append(form);
            // Both from one script, on timers: the browser driver holds back its next call while a page is on its way.
            setTimeout(() => form.requestSubmit(), 50);
            setTimeout(() => document.querySelector("nav.tabs a[href='/prospera/accounts']").click(), 400);
            """);

        await page.WaitForURLAsync("**/accounts");
        await page.WaitForTimeoutAsync(1700);
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
    }

    [Fact]
    public async Task A_slow_page_shows_what_was_pressed_at_once_and_fades_the_old_one()
    {
        var page = await PhoneAsync("/prospera/people");
        await page.RouteAsync("**/accounts", async route => { await Task.Delay(1500); await route.ContinueAsync(); });

        await Tab(page, "/prospera/accounts").ClickAsync();

        await Expect(Tab(page, "/prospera/accounts")).ToHaveAttributeAsync("aria-current", "page", new() { Timeout = 400 });
        await Expect(page.Locator("html")).ToContainClassAsync("is-loading");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await Expect(page.Locator("html")).Not.ToContainClassAsync("is-loading");
    }

    [Fact]
    public async Task A_link_to_part_of_a_page_starts_there()
    {
        await using var scene = await Scene.StartAsync(fixture); // it has a rule
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/people");
        await page.EvaluateAsync("window.kept = 1");
        await page.EvaluateAsync("""
            const a = document.createElement('a'); a.href = '/prospera/categories?view=rules#rules'; a.textContent = 'Rules';
            document.querySelector('main').append(a);
            a.click();
            """);

        await Expect(page.Locator("#rules")).ToBeFocusedAsync();
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task Going_back_to_a_refused_form_opens_its_page_without_sending_it_again()
    {
        var page = await PhoneAsync("/prospera/people");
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
        await Tab(page, "/prospera/accounts").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");

        await page.GoBackAsync();

        await Expect(page.Locator("h1")).ToContainTextAsync("Rename");
        await Expect(page.Locator(".field-error")).ToHaveCountAsync(0);
        Assert.Equal(1, posts);
    }

    [Theory]
    [InlineData("/prospera/accounts/00000000-0000-0000-0000-000000000001")]
    [InlineData("/prospera/accounts/00000000-0000-0000-0000-000000000001/edit")]
    [InlineData("/prospera/week?budget=00000000-0000-0000-0000-000000000001")]
    [InlineData("/prospera/profile/assistant")] // Foyer has no way in for one
    public async Task What_isnt_there_is_a_page_that_says_so(string address)
    {
        var page = await PhoneAsync("/prospera/people");
        var answer = await page.GotoAsync(fixture.BaseUrl + address);

        Assert.Equal(404, answer!.Status);
        await Expect(page.Locator("h1")).ToHaveTextAsync("There's nothing here");
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
    }

    private async Task<IPage> PhoneAsync(string path, int height = 844, bool go = true)
    {
        var page = await fixture.SignInAsync(name, width: 390, height: height);
        if (!go) return page;
        await page.GotoAsync(fixture.BaseUrl + path);
        await page.EvaluateAsync("window.kept = 1");
        return page;
    }

    private static ILocator Tab(IPage page, string href) => page.Locator($"nav.tabs a[href='{href}']");

    private static Task<bool> IsSameDocumentAsync(IPage page) => page.EvaluateAsync<bool>("window.kept === 1");

    // Not WaitForFunction, which the Content-Security-Policy refuses.
    private static async Task UntilAsync(IPage page, string script)
    {
        for (var i = 0; i < 100; i++)
        {
            try { if (await page.EvaluateAsync<bool>(script)) return; }
            catch (PlaywrightException) { /* another page is opening */ }
            await page.WaitForTimeoutAsync(50);
        }

        Assert.True(await page.EvaluateAsync<bool>(script), script);
    }
}
