using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>A panel over a page (js/panel.js), on /people: opening, every way out, a refusal, saving, one after another, and none of it without scripts.</summary>
public class PanelTests(E2eFixture fixture)
{
    private readonly string tag = new(Random.Shared.GetItems("abcdefghijklmnopqrstuvwxyz".AsSpan(), 10));

    [Theory]
    [InlineData("Escape")]
    [InlineData("Close")]
    [InlineData("Cancel")]
    [InlineData("beside")]
    [InlineData("Back")]
    public async Task It_opens_over_the_page_and_each_way_out_goes_back_to_it(string way)
    {
        var page = await OpenAsync("/prospera/people?a=1", phone: way == "beside");
        await page.OpenPanelAsync("Add person");

        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people/add?a=1");
        await Expect(page).ToHaveTitleAsync(new Regex("^Add person"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync("People");
        await Expect(page.Locator("#over [name=display_name]")).ToBeFocusedAsync();
        // Mise's timers write in the title too, four times a second.
        await page.WaitForTimeoutAsync(600);
        await Expect(page).ToHaveTitleAsync(new Regex("^Add person"));
        // Everything behind it is out of reach.
        for (var i = 0; i < 8; i++)
        {
            await page.Keyboard.PressAsync("Tab");
            Assert.False(await page.EvaluateAsync<bool>("document.getElementById('app').contains(document.activeElement)"));
        }

        await (way switch
        {
            "Escape" => page.Keyboard.PressAsync("Escape"),
            "Back" => page.GoBackAsync(),
            "beside" => page.Mouse.ClickAsync(195, 60),
            _ => page.Locator("#over").GetByRole(AriaRole.Link, new() { Name = way }).ClickAsync(),
        });

        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people?a=1");
        await Expect(page).ToHaveTitleAsync(new Regex("^People"));
        await Expect(page.Locator("main a[data-panel]").First).ToBeFocusedAsync();
        Assert.True(await IsSameDocumentAsync(page));
        await page.WaitForTimeoutAsync(600);
        await Expect(page).ToHaveTitleAsync(new Regex("^People"));

        await page.GoForwardAsync();
        await Expect(page.Locator("#over[open] h1")).ToHaveTextAsync("Add person");
        await page.GoBackAsync();
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Refused_it_stays_open_and_leaving_what_was_typed_asks_first()
    {
        var page = await OpenAsync("/prospera/people");
        await page.OpenPanelAsync("Add person");
        var typed = new string('x', 101);
        await page.FillAsync("#over [name=display_name]", typed);
        await page.ClickAsync("#over button[type=submit]");

        await Expect(page.Locator("#over .field-error")).ToBeVisibleAsync();
        await Expect(page.Locator("#over .notice--error")).ToBeFocusedAsync();
        await Expect(page.Locator("#over [name=display_name]")).ToHaveValueAsync(typed);
        await Expect(page.Locator("#over button[type=submit]")).ToBeEnabledAsync();
        Assert.Equal(1, await page.Locator("#over #panel").CountAsync());

        await page.Keyboard.PressAsync("Escape");
        await Expect(page.GetByText("Discard what you typed?")).ToBeVisibleAsync();
        await page.ClickAsync("text=Keep editing");
        await Expect(page.Locator("#over [name=display_name]")).ToHaveValueAsync(typed);
        await page.ClickAsync("#over [data-panel-close] >> nth=0");
        await page.ClickAsync("#over button:text-is('Discard')");

        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people");
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task Saved_it_closes_says_so_and_the_page_under_it_is_new()
    {
        var page = await OpenAsync("/prospera/people", phone: true);
        var name = $"Åsa {tag}";
        await page.OpenPanelAsync("Add person");
        await page.FillAsync("#over [name=display_name]", name);
        await page.Keyboard.PressAsync("Enter");

        await Expect(page.Locator("main strong", new() { HasText = name })).ToBeVisibleAsync();
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page.Locator("#prospera-said")).ToHaveTextAsync($"Added {name}");
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people");
        await Expect(page.Locator("main a[data-panel]").First).ToBeFocusedAsync();

        // From a menu, in the middle, by a button that says no and then one that says yes.
        await page.GetByRole(AriaRole.Button, new() { Name = $"More for {name}" }).ClickAsync();
        await page.OpenPanelAsync("Delete");
        await Expect(page.Locator("#over")).ToHaveClassAsync(new Regex("over--modal"));
        await page.ClickAsync($"#over >> text=Keep {name}");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = $"More for {name}" })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.OpenPanelAsync("Delete");
        await page.ClickAsync("#over button:text-is('Delete person')");

        await Expect(page.Locator("main strong", new() { HasText = name })).ToHaveCountAsync(0);
        await Expect(page.Locator("#prospera-said")).ToHaveTextAsync("Deleted");
        Assert.True(await IsSameDocumentAsync(page));
        // Closing one never leaves its address behind.
        await page.GoBackAsync();
        await Expect(page).Not.ToHaveURLAsync(new Regex("delete|add"));
    }

    [Fact]
    public async Task One_takes_the_place_of_another_and_a_plain_link_leaves()
    {
        var page = await OpenAsync("/prospera/people");
        await page.OpenPanelAsync("Add person");
        // No panel links to another yet, so this stands in for one, and for a link to a page.
        await page.EvaluateAsync("""
            const link = document.querySelector('main a[href$="/rename"]').cloneNode(true);
            link.textContent = 'Another';
            const plain = document.createElement('a');
            plain.href = '/prospera/accounts';
            plain.textContent = 'Every account';
            document.querySelector('#over .over-body').prepend(link, plain);
            """);
        await page.OpenPanelAsync("Another");
        await Expect(page.Locator("#over h1")).ToContainTextAsync("Rename");
        await Expect(page.Locator("#over [data-panel-back]")).ToHaveTextAsync("Back to Add person");

        await page.ClickAsync("#over [data-panel-back]");
        await Expect(page.Locator("#over h1")).ToHaveTextAsync("Add person");
        await page.GoForwardAsync();
        await Expect(page.Locator("#over h1")).ToContainTextAsync("Rename");

        // Close leaves both.
        await page.ClickAsync("#over .over-head [data-panel-close]");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people");

        await page.OpenPanelAsync("Add person");
        await page.EvaluateAsync("document.querySelector('#over .over-body').insertAdjacentHTML('afterbegin', '<a href=\"/prospera/accounts\">Every account</a>')");
        await page.ClickAsync("#over >> text=Every account");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await page.GoBackAsync();
        await Expect(page.Locator("#over[open] h1")).ToHaveTextAsync("Add person");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("People");
        await page.GoBackAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        Assert.True(await IsSameDocumentAsync(page));
    }

    [Fact]
    public async Task Reloaded_it_is_a_page_and_its_close_leads_back()
    {
        var page = await OpenAsync("/prospera/people?a=1");
        await page.OpenPanelAsync("Add person");
        await page.ReloadAsync();

        await Expect(page.Locator("main #panel h1")).ToHaveTextAsync("Add person");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await page.FillAsync("[name=display_name]", $"Paged {tag}");
        await page.ClickAsync("main button[type=submit]");
        await Expect(page.Locator("main strong", new() { HasText = $"Paged {tag}" })).ToBeVisibleAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people?a=1");

        await page.GotoAsync(fixture.BaseUrl + "/prospera/people/add?a=1");
        await page.ClickAsync("main [data-panel-close] >> nth=0");
        await Expect(page.Locator("h1")).ToHaveTextAsync("People");
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people?a=1");
    }

    [Fact]
    public async Task What_the_panel_was_about_may_have_gone_and_a_failure_shows_in_it()
    {
        var page = await OpenAsync("/prospera/people");
        await page.OpenPanelAsync("Add person");
        await page.RouteAsync("**/people/add", r => r.Request.Method == "POST" ? r.AbortAsync() : r.ContinueAsync());
        await page.FillAsync("#over [name=display_name]", $"Gone {tag}");
        await page.ClickAsync("#over button[type=submit]");
        await Expect(page.Locator("#over #request-failed")).ToBeVisibleAsync();
        await page.UnrouteAllAsync();
        await page.ClickAsync("#over button[type=submit]");
        var row = page.Locator("main li", new() { HasText = $"Gone {tag}" });
        await Expect(row).ToBeVisibleAsync();

        await row.GetByRole(AriaRole.Link, new() { Name = $"Rename Gone {tag}" }).ClickAsync();
        await Expect(page.Locator("#over [name=display_name]")).ToBeVisibleAsync();
        var other = await page.Context.NewPageAsync();
        await other.GotoAsync(page.Url.Replace("/rename", "/delete", StringComparison.Ordinal));
        await other.ClickAsync("button:text-is('Delete person')");
        await Expect(other.Locator("h1")).ToHaveTextAsync("People");
        await page.FillAsync("#over [name=display_name]", "Typed");
        await page.ClickAsync("#over button[type=submit]");

        await Expect(page.Locator("#over .notice--error")).ToContainTextAsync("no longer here");
        await Expect(page.Locator("#over [name=display_name]")).ToHaveValueAsync("Typed");
    }

    /// <summary>The server did it, and the phone never heard: pressing Save again says so, and adds nothing.</summary>
    [Fact]
    public async Task Saved_again_after_its_answer_was_lost_it_is_saved_once()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/people");
        await page.OpenPanelAsync("Add person");
        await page.FillAsync("#over [name=display_name]", "Robin");
        var sent = 0;
        await page.RouteAsync("**/prospera/people/add", async r =>
        {
            if (r.Request.Method != "POST" || sent++ > 0) { await r.ContinueAsync(); return; }
            await r.FetchAsync(new() { MaxRedirects = 0 });
            await r.AbortAsync();
        });
        await page.ClickAsync("#over button[type=submit]");
        await Expect(page.Locator("#over #request-failed")).ToHaveTextAsync("That didn't work. Try again: it won't be saved twice.");

        await page.ClickAsync("#over button[type=submit]");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page.Locator("#prospera-said")).ToHaveTextAsync("This was saved already");
        await Expect(page.Locator("main strong", new() { HasText = "Robin" })).ToHaveCountAsync(1);
        Assert.Single((await scene.Api.CallAsync<ListPeopleResponse>(HttpMethod.Get, "/prospera/v1/people")).People, p => p.DisplayName == "Robin");
    }

    /// <summary>Saved, with the next page slow to come: the panel waits for it, asks for it once, and its button can't be pressed again meanwhile.</summary>
    [Fact]
    public async Task Saved_it_waits_for_a_slow_page_and_offers_nothing_to_press()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await page.ClickAsync("a[href='/prospera/accounts/add'] >> visible=true");
        var form = page.Locator("#over form[action='/prospera/accounts/add']");
        await form.Locator("[name=name]").FillAsync("Holidays");
        await form.Locator("[name=opening_date]").FillAsync("2026-01-01");
        await form.Locator("[name=opening_balance_cents]").FillAsync("10.00");
        await form.Locator("label.check:has([name=owners])").First.ClickAsync();

        var (posts, asked, held) = (0, 0, new TaskCompletionSource());
        await page.RouteAsync(new System.Text.RegularExpressions.Regex("/prospera/accounts/(add|[0-9a-f-]{36})$"), async r =>
        {
            if (r.Request.Method == "POST") Interlocked.Increment(ref posts);
            else
            {
                Interlocked.Increment(ref asked);
                await held.Task;
            }

            await r.ContinueAsync();
        });
        var next = page.WaitForRequestAsync(new System.Text.RegularExpressions.Regex("/prospera/accounts/[0-9a-f-]{36}$"));
        await form.Locator("button[type=submit]").ClickAsync();
        await next;
        await page.WaitForTimeoutAsync(500); // for whatever the answer still does
        await Expect(form.Locator("button[type=submit]")).ToBeDisabledAsync();
        await form.Locator("[name=name]").PressAsync("Enter");

        held.SetResult();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Holidays");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        Assert.Equal((1, 1), (posts, asked));
    }

    /// <summary>The page after it fails or never comes: it is said to be saved all the same, and nobody is left in the panel.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saved_and_the_page_after_it_does_not_come_it_says_so(bool answers)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await page.ClickAsync("a[href='/prospera/accounts/add'] >> visible=true");
        var form = page.Locator("#over form[action='/prospera/accounts/add']");
        await form.Locator("[name=name]").FillAsync("Holidays");
        await form.Locator("[name=opening_date]").FillAsync("2026-01-01");
        await form.Locator("[name=opening_balance_cents]").FillAsync("10.00");
        await form.Locator("label.check:has([name=owners])").First.ClickAsync();
        var over = new TaskCompletionSource();
        // Only as this page asks for it: the browser going there itself is answered.
        await page.RouteAsync(new System.Text.RegularExpressions.Regex("/prospera/accounts/[0-9a-f-]{36}$"), async r =>
        {
            if (!r.Request.Headers.ContainsKey("x-prospera-page")) await r.ContinueAsync();
            else if (answers) await r.FulfillAsync(new() { Status = 401 });
            else
            {
                await over.Task;
                await r.AbortAsync();
            }
        });
        await form.Locator("button[type=submit]").ClickAsync();

        if (answers) await Expect(page.Locator("main h1")).ToHaveTextAsync("Holidays"); // signed out, this would be the sign-in
        else
        {
            await Expect(page.Locator("#over #prospera-said")).ToContainTextAsync("Added");
            await Expect(page.Locator("#over")).ToBeHiddenAsync(new() { Timeout = 15_000 });
            await Expect(page.Locator("#prospera-said")).ToContainTextAsync("Added");
        }

        await Expect(page.Locator("#request-failed")).ToHaveCountAsync(0);
        over.SetResult();
        Assert.Contains((await scene.Api.CallAsync<ListAccountsResponse>(HttpMethod.Get, "/prospera/v1/accounts")).Accounts, a => a.Name == "Holidays");
    }

    /// <summary>The page under a panel is the one it was opened from, however late another comes: its answer goes by that.</summary>
    [Fact]
    public async Task A_tab_that_answers_late_doesnt_replace_the_page_under_a_panel()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/people");
        var late = SlowAccountsAsync(page);
        await page.ClickAsync("nav.tabs a[href='/prospera/accounts']");
        await page.OpenPanelAsync("Add person");
        await page.FillAsync("#over [name=display_name]", "Robin");
        await (await late);
        await page.WaitForTimeoutAsync(500);

        await Expect(page.Locator("main h1")).ToHaveTextAsync("People");
        await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/prospera/people/add");
        await Expect(page.Locator("nav.tabs [aria-current=page]")).ToHaveTextAsync("Home");
        await page.ClickAsync("#over button[type=submit]");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page.Locator("main strong", new() { HasText = "Robin" })).ToHaveCountAsync(1);
        Assert.Single((await scene.Api.CallAsync<ListPeopleResponse>(HttpMethod.Get, "/prospera/v1/people")).People, p => p.DisplayName == "Robin");
    }

    [Fact]
    public async Task Going_back_before_a_tab_answers_stays_back()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/people");
        await page.ClickAsync("nav.tabs a[href='/prospera/week']");
        await page.WaitForURLAsync("**/prospera/week");
        var late = SlowAccountsAsync(page);
        await page.ClickAsync("nav.tabs a[href='/prospera/accounts']");
        await page.EvaluateAsync("history.back()");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("People");
        await (await late);
        await page.WaitForTimeoutAsync(500);

        await Expect(page.Locator("main h1")).ToHaveTextAsync("People");
        await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/prospera/people");
        await Expect(page.Locator("nav.tabs [aria-current=page]")).ToHaveTextAsync("Home");
    }

    /// <summary>Holds Accounts back for a while. What it gives ends once the page has been answered.</summary>
    private static async Task<Task> SlowAccountsAsync(IPage page)
    {
        var answered = new TaskCompletionSource();
        page.RequestFinished += (_, r) => { if (r.Url.EndsWith("/prospera/accounts", StringComparison.Ordinal)) answered.TrySetResult(); };
        page.RequestFailed += (_, r) => { if (r.Url.EndsWith("/prospera/accounts", StringComparison.Ordinal)) answered.TrySetResult(); };
        await page.RouteAsync("**/prospera/accounts", async r => { await Task.Delay(3000); await r.ContinueAsync(); });
        return answered.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>A button in the page swaps the whole of it, with a dialog of its own.</summary>
    [Fact]
    public async Task One_opens_over_the_page_after_a_button_in_it_was_used()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var other = await scene.AddAccountAsync("Savings", AccountKind.Savings, 100_000);
        // Words of its own for each: linking one links the others that say the same.
        foreach (var day in new[] { 3, 10, 17 })
        {
            foreach (var (account, cents) in new[] { (scene.Everyday, -20_000L - day), (other, 20_000L + day) })
            {
                await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Scene.Day(new(2026, 12, day)), AmountCents = cents, Description = $"Move {new[] { "one", "two", "three" }[day / 7]}" });
            }
        }

        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transfers");
        await page.EvaluateAsync("window.kept = 1");
        var pairs = page.Locator(".tr-pairs form button");
        var before = await pairs.CountAsync();
        await pairs.First.ClickAsync();
        await Expect(pairs).Not.ToHaveCountAsync(before);

        await page.Locator("main a[data-panel]").Locator("visible=true").First.ClickAsync();
        await Expect(page.Locator("#over[open] #panel[data-kind]")).ToBeVisibleAsync();
        await Expect(page.Locator("#over")).ToHaveCountAsync(1);
        Assert.Equal(1, await page.EvaluateAsync<int>("window.kept ?? 0"));
    }

    [Fact]
    public async Task A_slow_one_shows_at_once_that_it_is_coming()
    {
        var page = await OpenAsync("/prospera/people");
        await page.RouteAsync("**/people/add", async r => { await Task.Delay(1500); await r.ContinueAsync(); });
        await page.ClickAsync("main a:has-text('Add person')");

        await Expect(page.Locator("#over[open] .shape").First).ToBeVisibleAsync(new() { Timeout = 1000 });
        await Expect(page.Locator("#over [name=display_name]")).ToBeFocusedAsync();

        // Given up on while it is on its way, it doesn't open after all.
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await page.ClickAsync("main a:has-text('Add person')");
        await Expect(page.Locator("#over[open]")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.WaitForTimeoutAsync(2000);
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(fixture.BaseUrl + "/prospera/people");
    }

    [Fact]
    public async Task Without_scripts_it_is_a_page()
    {
        var page = await fixture.SignInAsync("alex-" + tag, javaScript: false);
        await page.GotoAsync(fixture.BaseUrl + "/prospera/people?a=1");
        await page.OpenPanelAsync("Add person", javaScript: false);
        Assert.Equal(fixture.BaseUrl + "/prospera/people/add?a=1", page.Url);
        await page.ClickAsync("main [data-panel-close] >> nth=0");
        Assert.Equal(fixture.BaseUrl + "/prospera/people?a=1", page.Url);
    }

    [Fact]
    public async Task Needs_a_look_is_foyers_from_any_page_and_prosperas_own_looks_further_ahead()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SpendAsync(new(2026, 12, 20), -500, "Nobody knows", "");
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/shares");
        await Expect(page.Locator(".tools a[href='/attention'] b")).ToContainTextAsync(new Regex("[1-9]"));

        await page.ClickAsync(".tools a[href='/attention']");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Needs a look");
        await Expect(page.Locator("#main")).ToContainTextAsync("no category");
        await page.GotoAsync(scene.Host.BaseUrl + E2eHost.Overview);
        await page.ClickAsync("section[aria-labelledby=look] a[data-panel]");

        await Expect(page.Locator("#over h1")).ToHaveTextAsync("Needs a look");
        await Expect(page.Locator("#over")).ToContainTextAsync("no category");
        await Expect(page.Locator("#look-ahead [data-quiet]")).ToHaveCountAsync(0);
        await page.ClickAsync("#over >> text=Choose >> nth=0");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");
        await Expect(page.Locator("#over")).ToBeHiddenAsync();
    }

    private async Task<IPage> OpenAsync(string path, bool phone = false)
    {
        var page = phone ? await fixture.SignInAsync("alex-" + tag, width: 390, height: 844) : await fixture.SignInAsync("alex-" + tag);
        await page.GotoAsync(fixture.BaseUrl + path);
        await page.EvaluateAsync("window.kept = 1");
        return page;
    }

    private static Task<bool> IsSameDocumentAsync(IPage page) => page.EvaluateAsync<bool>("window.kept === 1");
}
