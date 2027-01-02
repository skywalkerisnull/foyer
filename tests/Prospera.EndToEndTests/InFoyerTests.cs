using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using Prospera.Server;
using Prospera.Server.Transactions;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Prospera as a part of Foyer: in the same server or in one of its own, stopped, turned off, and to a child, who finds nothing of it.</summary>
public sealed class InFoyerTests(E2eFixture fixture, Services services) : IClassFixture<Services>
{
    private const string Gone = "Prospera isn't available just now";

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task It_works_whole_and_split_and_a_stopped_one_takes_only_itself(bool split, bool javaScript)
    {
        await using var foyer = await StartAsync(split);
        var page = await SignInAsync(foyer, "alex", javaScript, "prospera/overview");
        await page.GetByLabel("I'm new").CheckAsync();
        await page.ClickAsync("button:text-is('Continue')");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Home");
        await page.ClickAsync("nav.tabs a[href='/prospera/accounts']");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Accounts");
        await SetUpAsync(foyer);

        // Home and its search have it.
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("#main")).ToContainTextAsync("Net worth $1,");
        await page.ClickAsync("main a:text-is('Choose')");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Transactions");
        await page.ClickAsync("a[aria-label=Search]");
        await page.Locator("input[name=q]").FillAsync("Corner");
        await page.Locator("input[name=q]").PressAsync("Enter");
        await page.Locator("a.li", new() { HasText = "Corner Grocer" }).ClickAsync();
        await Expect(page.Locator("#panel h1")).ToHaveTextAsync("Corner Grocer");

        // A panel, saved, and a file.
        await page.GotoAsync(foyer.Address + "prospera/people");
        await page.OpenPanelAsync("Add person", javaScript);
        await page.FillAsync("#panel [name=display_name]", "Sam");
        await page.ClickAsync("#panel button[type=submit]");
        await Expect(page.Locator("main strong", new() { HasText = "Sam" })).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "prospera/transactions");
        await page.GetByRole(AriaRole.Button, new() { Name = "More for these transactions" }).ClickAsync();
        var file = await page.RunAndWaitForDownloadAsync(() => page.Locator("main a[href^='/prospera/export/']").First.ClickAsync());
        Assert.EndsWith(".xlsx", file.SuggestedFilename, StringComparison.Ordinal);
        if (!split) return;

        await foyer.StopOneAsync("prospera");
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.GetByText(Gone).First).ToBeVisibleAsync();
        var answer = await page.GotoAsync(foyer.Address + "prospera/week");
        Assert.True(answer!.Status >= 500);
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync(); // still Foyer's page

        await foyer.StartOneAsync("prospera");
        await Arrangement.SettleAsync();
        await page.GotoAsync(foyer.Address + "prospera/people");
        await Expect(page.Locator("main strong", new() { HasText = "Sam" })).ToBeVisibleAsync();
    }

    /// <summary>What it links by itself is changed among the home's settings, and Prospera goes by it wherever it runs. With FOYER_SHOTS set to a folder, how they look is put there.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task What_it_links_by_itself_is_chosen_on_the_settings_page(bool split, bool javaScript)
    {
        await using var foyer = await StartAsync(split);
        var page = await SignInAsync(foyer, "alex", javaScript, "settings/apps/prospera");
        var here = foyer.Of("prospera").Services.GetRequiredService<Foyer.ISettings>();
        foreach (var (setting, usual, title) in new[] { (TransferSettings.LinkBothSides, true, "Link transfers by themselves"), (TransferSettings.MarkOneSide, false, "Take one side for a transfer by its words"), (TransferSettings.PairStraightThrough, false, "Zero out money that went straight through") })
        {
            var row = page.Locator($"[id='{setting.Id}']");
            await UnfoldAsync();
            await Expect(row).ToContainTextAsync(title);
            await Expect(row.GetByRole(AriaRole.Switch)).ToBeCheckedAsync(new() { Checked = usual });

            // It once wasn't saved within the time, and nothing said why: whether the page was ready when it was pressed, and what was sent and answered.
            var before = await page.EvaluateAsync<string>("() => document.readyState");
            var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
            void Sent(object? _, IRequest r) { if (r.Method == "POST") sent.Enqueue($"sent {r.Url}"); }
            void Answered(object? _, IResponse r) { if (r.Request.Method == "POST") sent.Enqueue($"{r.Status} {r.Url}"); }
            void Failed(object? _, IRequest r) { if (r.Method == "POST") sent.Enqueue($"failed {r.Failure} {r.Url}"); }
            page.Request += Sent; page.Response += Answered; page.RequestFailed += Failed;
            await row.GetByRole(AriaRole.Switch).SetCheckedAsync(!usual);
            if (!javaScript) await row.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            try { await Expect(row.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved."); }
            catch (PlaywrightException e) { throw new InvalidOperationException($"{setting.Id} wasn't saved. The page was \"{before}\" when it was pressed. Then: {(sent.IsEmpty ? "nothing was sent" : string.Join("; ", sent))}", e); }
            finally { page.Request -= Sent; page.Response -= Answered; page.RequestFailed -= Failed; }
            await InUseAsync(!usual);
            await page.ReloadAsync();
            await UnfoldAsync();
            await Expect(row.GetByRole(AriaRole.Switch)).ToBeCheckedAsync(new() { Checked = !usual });
            if (javaScript && !split) await PictureAsync(row, setting.Id);

            await row.GetByRole(AriaRole.Button, new() { Name = "Put back to" }).ClickAsync();
            await Expect(row.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved.");
            await Expect(row.GetByRole(AriaRole.Switch)).ToBeCheckedAsync(new() { Checked = usual });
            await InUseAsync(usual);

            // It's in its group, which stays open only for what was just saved.
            async Task UnfoldAsync()
            {
                if (!await row.IsVisibleAsync()) await page.Locator("details.group", new() { Has = row }).Locator("summary").First.ClickAsync();
                await Expect(row).ToBeVisibleAsync();
            }

            async Task InUseAsync(bool so)
            {
                // A container of its own reads what was chosen every two seconds.
                for (var i = 0; i < 50 && here.Get(setting) != so; i++) await Task.Delay(100, TestContext.Current.CancellationToken);
                Assert.Equal(so, here.Get(setting));
            }
        }

        async Task PictureAsync(ILocator row, string name)
        {
            if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
            foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
            {
                await page.SetViewportSizeAsync(width, 844);
                await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                await row.ScrollIntoViewIfNeededAsync();
                await page.ScreenshotAsync(new() { Path = $"{folder}/settings-{name}-{width}{scheme}.png" });
            }

            await page.SetViewportSizeAsync(1280, 720);
        }
    }

    [Fact]
    public async Task What_is_due_on_the_calendar_opens_its_page()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/calendar/shows");
        await page.Locator("input.sw2[value='prospera.calendar_income']").CheckAsync();
        await Expect(page.Locator("#shows-said")).ToHaveTextAsync("Saved.");
        await page.GotoAsync(scene.Host.BaseUrl + "/calendar?from=2027-01-01");

        var pay = page.Locator("main .li", new() { HasText = "Money in" }).First;
        var name = await pay.Locator("strong").InnerTextAsync();
        await Expect(pay).Not.ToContainTextAsync("$");
        await pay.Locator("a").ClickAsync();

        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/prospera/recurring/[0-9a-f-]+/\\d{4}-\\d\\d-\\d\\d$"));
        await Expect(page.Locator("h1", new() { HasText = name })).ToBeVisibleAsync();
    }

    /// <summary>Money in turned on and a category unticked, by pressing and by plain forms, and the month goes by both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_shows_on_the_calendar_is_a_persons_own_choice(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        foreach (var (name, group) in new[] { ("Zoo pass", "Outings"), ("Water", "House") })
        {
            var category = await scene.Api.CallAsync<Category>(HttpMethod.Post, "/prospera/v1/categories", new CreateCategoryRequest { Name = name + "s", Group = group, Kind = CategoryKind.Spending });
            await scene.Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = name, Kind = RecurringKind.Bill, AccountId = scene.Everyday.Id, CategoryId = category.Id, AmountCents = -40_00, Frequency = Frequency.Monthly, FirstDue = Scene.Day(new(2027, 1, 12)), MatchText = name,
            });
        }

        var page = await scene.SignInAsync(javaScript);
        var month = scene.Host.BaseUrl + "/calendar?view=month&day=2027-01-12";
        await page.GotoAsync(month);
        var cal = page.Locator("#cal");
        await Expect(cal).ToContainTextAsync("Zoo pass");
        await Expect(cal).ToContainTextAsync("Water");
        await Expect(cal).Not.ToContainTextAsync("Employer Pay");

        await page.GetByRole(AriaRole.Link, new() { Name = "What shows on your calendar" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("What shows on your calendar");
        await page.Locator("input.sw2[value='prospera.calendar_income']").CheckAsync();
        if (!javaScript) await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#shows-said")).ToHaveTextAsync("Saved.");
        await page.GetByRole(AriaRole.Link, new() { Name = "Choose which bills, by category" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Bills on your calendar");
        await page.GetByLabel("Zoo passs").UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#main")).ToContainTextAsync("Saved.");
        await Expect(page.GetByLabel("Zoo passs")).Not.ToBeCheckedAsync();

        await page.GotoAsync(month);
        await Expect(cal).ToContainTextAsync("Water");
        await Expect(cal).ToContainTextAsync("Employer Pay");
        await Expect(cal).Not.ToContainTextAsync("Zoo pass");
        await Expect(cal).Not.ToContainTextAsync("$");
        await page.GotoAsync(scene.Host.BaseUrl + "/calendar/shows");
        await Expect(page.Locator("#calendar-shows")).ToContainTextAsync("1 category hidden");
        // Prospera's own list still has it.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/recurring?show=weeks");
        await Expect(page.Locator("#main")).ToContainTextAsync("Zoo pass");
    }

    [Fact]
    public async Task On_home_what_is_safe_to_spend_comes_first_then_net_worth()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl);

        var card = page.Locator("section", new() { HasText = "Net worth" });
        await Expect(card.Locator("h2")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\$[\d,]+\.\d\d safe to spend$"));
        await Expect(card).ToContainTextAsync("in Alex's budget until Fri 1 Jan");
        await card.GetByRole(AriaRole.Link, new() { Name = "This week" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/prospera/week");
    }

    /// <summary>A panel is at the end of the body, where the shell's styles reach. app.css takes them back: here each is held against the same panel where they don't.</summary>
    [Fact]
    public async Task The_shells_styles_change_nothing_in_an_open_panel()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync();
        var found = new List<string>();
        foreach (var address in (string[])["/prospera/accounts/add", "/prospera/week/add", "/prospera/recurring/add", "/prospera/transactions/add", "/prospera/transactions/filter", "/prospera/goals/add",
            "/prospera/loans/new", "/prospera/shares/add", "/prospera/people/add", "/prospera/attention", "/prospera/net-worth", "/prospera/forecast/assumptions", "/prospera/week/plan"])
        {
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/people");
            await page.EvaluateAsync("""
                address => { const a = Object.assign(document.createElement('a'), { href: address, textContent: 'Open' }); a.dataset.panel = ''; document.getElementById('main').append(a); a.click(); }
                """, address);
            await Expect(page.Locator("#over[open] #panel[data-kind]")).ToBeVisibleAsync();
            await Expect(page.Locator("#over [data-later]")).ToHaveCountAsync(0);
            found.AddRange(await page.EvaluateAsync<string[]>("""
                address => {
                    const all = document.querySelector('body > div.prospera'), els = [...all.querySelectorAll('*')], own = document.createElement('main');
                    const looks = () => els.map(e => Object.fromEntries([...getComputedStyle(e)].map(name => [name, getComputedStyle(e)[name]])));
                    own.dataset.own = ''; own.style.display = 'contents'; document.body.append(own);
                    own.append(all); const alone = looks();
                    document.body.append(all); const here = looks();
                    own.remove();
                    return els.flatMap((e, i) => Object.keys(here[i]).filter(name => here[i][name] !== alone[i][name]).slice(0, 3)
                        .map(name => `${address}: ${e.tagName}.${e.getAttribute('class')} ${name} is ${here[i][name]}, not ${alone[i][name]}`)).slice(0, 5);
                }
                """, address));
        }

        Assert.True(found.Count == 0, string.Join('\n', found));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Turned_off_nothing_is_left_of_it_until_it_is_turned_on(bool split)
    {
        await using var foyer = await StartAsync(split);
        await SetUpAsync(foyer);
        var page = await SignInAsync(foyer, "alex");
        await Expect(page.Locator("#main")).ToContainTextAsync("Net worth");

        await TurnAsync(false);
        await page.GotoAsync(foyer.Address.ToString());
        Assert.DoesNotContain("prospera", await WrittenAsync(page), StringComparison.OrdinalIgnoreCase);
        await page.GotoAsync(foyer.Address + "prospera/week");
        await Expect(page.Locator("h1")).ToHaveTextAsync("There's nothing here");

        await TurnAsync(true);
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("#main")).ToContainTextAsync("Net worth");

        async Task TurnAsync(bool on)
        {
            await page.GotoAsync(foyer.Address + "settings/apps");
            await page.GetByRole(AriaRole.Switch, new() { Name = "Prospera on" }).ClickAsync();
            await Expect(page.Locator("#switcher nav a", new() { HasText = "Prospera" })).ToHaveCountAsync(on ? 1 : 0);
            await Arrangement.SettleAsync();
        }
    }

    /// <summary>No amount is kept on a device (ADR-0003), not even as Foyer's Home, which the service worker saves.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_home_a_phone_keeps_has_nothing_of_it(bool split)
    {
        await using var foyer = await StartAsync(split);
        await SetUpAsync(foyer);
        var page = await SignInAsync(foyer, "parent", workers: ServiceWorkerPolicy.Allow);
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("#main")).ToContainTextAsync("Net worth $1,");
        await Expect(page.Locator("#main")).ToContainTextAsync("no category");
        await page.UntilAsync("async () => !!(await (await caches.open('foyer-pages-v1')).match('/'))");

        await page.Context.ClearCookiesAsync();
        await page.Context.SetOfflineAsync(true);
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("html[data-saved]")).ToHaveCountAsync(1);
        await Expect(page.Locator("#main h1")).ToBeVisibleAsync();
        await Expect(page.Locator("#main")).Not.ToContainTextAsync("$");
        await Expect(page.Locator("#main")).Not.ToContainTextAsync("no category");
        await Expect(page.Locator("#main")).Not.ToContainTextAsync(Gone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_child_finds_no_trace_of_it(bool split)
    {
        await using var foyer = await StartAsync(split);
        await SetUpAsync(foyer);
        var page = await SignInAsync(foyer, "child-robin");
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Request += (_, r) => { if (r.Url.Contains("prospera", StringComparison.OrdinalIgnoreCase)) asked.Enqueue(r.Url); };
        foreach (var address in (string[])["", "search", "attention", "people", "notifications"])
        {
            await page.GotoAsync(foyer.Address + address);
            Assert.DoesNotContain("prospera", await WrittenAsync(page), StringComparison.OrdinalIgnoreCase);
        }

        await page.GotoAsync(foyer.Address + "search");
        await page.Locator("input[name=q]").FillAsync("Corner");
        await page.Locator("input[name=q]").PressAsync("Enter");
        await Expect(page.Locator("#main")).ToContainTextAsync("Nothing found");
        Assert.Empty(asked);
        await page.GotoAsync(foyer.Address + "prospera/week");
        await Expect(page.Locator("h1")).ToHaveTextAsync("There's nothing here");
        await Expect(page.Locator("#main")).Not.ToContainTextAsync("Prospera");
    }

    /// <summary>Every part's stylesheets and scripts are on every page. Without another part's, each page is exactly what it is with them. Feeding's aren't tried on Home, where its own card is.</summary>
    [Fact]
    public async Task Its_styles_change_nothing_of_the_other_pages_and_theirs_nothing_of_its()
    {
        var page = await fixture.SignInAsync("alex-styles");
        var found = new List<string>();
        foreach (var (address, other) in (IEnumerable<(string, string)>)
        [
            ("/", "prospera"), ("/search", "prospera"), ("/attention", "prospera"), ("/people", "prospera"), ("/settings", "prospera"), ("/settings/apps/mise", "prospera"), ("/mise/plan", "prospera"), ("/mise/recipes", "prospera"), ("/mise/shopping", "prospera"),
            ("/prospera/overview", "mise"), ("/prospera/accounts", "mise"), ("/prospera/people", "mise"), ("/prospera/people/add", "mise"), ("/prospera/transactions", "mise"),
            ("/settings", "feeding"), ("/mise/plan", "feeding"), ("/mise/recipes", "feeding"), ("/prospera/overview", "feeding"), ("/prospera/categories", "feeding"), ("/prospera/people", "feeding"),
            ("/feeding", "prospera"), ("/feeding", "mise"), ("/feeding/timeline", "prospera"),
        ])
        {
            await page.GotoAsync(fixture.BaseUrl + address);
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            found.AddRange((await page.EvaluateAsync<string[]>("""
                async other => {
                    // Feeding's own sheet, shut until the plus is pressed, is on every page and is its to style.
                    const all = 'html, body, #app, #app *:not(dialog.fd-sheet, dialog.fd-sheet *)';
                    const theirs = [...document.querySelectorAll('link[rel=stylesheet]')].filter(l => l.getAttribute('href').startsWith(`/${other}/`));
                    if (!theirs.length) return ['has no styles of ' + other];
                    await Promise.allSettled(document.getAnimations().map(a => { try { a.finish(); } catch { a.cancel(); } }));
                    const look = () => [...document.querySelectorAll(all)].map(e => { const s = getComputedStyle(e); return [...s].map(p => p + ':' + s.getPropertyValue(p)); });
                    const names = [...document.querySelectorAll(all)].map(e => e.tagName + '.' + e.className);
                    const before = look();
                    theirs.forEach(l => l.disabled = true);
                    const after = look();
                    const wrong = [];
                    before.forEach((one, i) => { const change = one.filter(p => !after[i].includes(p) && !p.startsWith('--')); if (change.length) wrong.push(names[i] + ' ' + change.slice(0, 3)); });
                    return wrong.slice(0, 5);
                }
                """, other)).Select(f => $"{address}: {f}"));
            if (other == "prospera" && await page.EvaluateAsync<int>("document.querySelectorAll('.prospera').length") > 0) found.Add($"{address}: its scripts have put something in the page");
        }

        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
    }

    /// <summary>The whole page, but for the shell's drawings: one of them, for each part there could be, goes by its name.</summary>
    private static async Task<string> WrittenAsync(IPage page) => System.Text.RegularExpressions.Regex.Replace(await page.ContentAsync(), "<symbol .*?</symbol>", "", System.Text.RegularExpressions.RegexOptions.Singleline);

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults());

    /// <summary>Kim, with an account and a transaction that has no category.</summary>
    private static async Task SetUpAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        var kim = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        var account = await api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = "Everyday", Kind = AccountKind.Transaction, OpeningDate = Scene.Day(new(2026, 1, 1)), OpeningBalanceCents = 1_234_00, Source = BalanceSource.Transactions,
            Owners = { new AccountOwner { PersonId = kim.Id, BasisPoints = 10000 } },
        });
        await api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Scene.Day(new(2026, 12, 1)), AmountCents = -12_00, Description = "Corner Grocer" });
    }

    private async Task<IPage> SignInAsync(Arrangement foyer, string username, bool javaScript = true, string at = "", ServiceWorkerPolicy workers = ServiceWorkerPolicy.Block)
    {
        var page = await (await fixture.Browser.NewContextAsync(new() { JavaScriptEnabled = javaScript, ServiceWorkers = workers })).NewPageAsync();
        await page.GotoAsync(foyer.Address + at);
        await page.FillAsync("input[name=username]", username);
        await page.ClickAsync("input[type=submit]");
        await Expect(page.Locator("#me")).ToBeVisibleAsync();
        return page;
    }
}
