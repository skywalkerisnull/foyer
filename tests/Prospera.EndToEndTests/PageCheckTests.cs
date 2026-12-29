using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using Prospera.UnitTests.Feeds;

namespace Prospera.EndToEndTests;

/// <summary>
/// Every page of a household with everything set up, with its forms open: nothing sideways, nothing in the console, nothing that
/// axe finds, on a phone nothing too small to tap, and a tooltip on every chart. The same for each panel, opened over the first page with a link to it. JourneyTests looks at sideways scrolling with long names, and in WebKit.
/// </summary>
public sealed class PageCheckTests(E2eFixture fixture)
{
    private const int Tabs = 4;

    [Fact]
    public async Task Every_page_is_in_order()
    {
        var bank = new StandInProvider { ConsentEnds = new(2026, 12, 30, 2, 0, 0, TimeSpan.Zero) };
        await using var scene = await Scene.StartAsync(fixture, [bank]);
        var opened = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var (envelope, scenario) = await scene.SetUpAsync();
        // For the money flow: on through a holding account, some of it and back.
        var holding = await scene.AddAccountAsync("Loan holding", AccountKind.Savings, 5_000);
        await scene.TransferAsync(scene.Everyday, holding, new(2026, 12, 19), 210_000);
        await scene.TransferAsync(holding, scene.Loan, new(2026, 12, 21), 200_000);
        await scene.TransferAsync(holding, scene.Everyday, new(2026, 12, 22), 1_000);
        var pay = (await scene.Api.CallAsync<ListRecurringItemsResponse>(HttpMethod.Get, "/prospera/v1/recurring")).Items.First(i => i.Kind == RecurringKind.Income);
        // For the year ahead: one that comes seldom, with a last time.
        await scene.SpendAsync(new(2026, 1, 12), -124_000, "Car insurer", "Insurance");
        await scene.Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Car insurance", Kind = RecurringKind.Bill, AccountId = scene.Everyday.Id, CategoryId = scene.Category("Insurance"), AmountCents = -130_000,
            Frequency = Frequency.Yearly, FirstDue = Scene.Day(new(2027, 1, 14)), MatchText = "Car insurer",
        });
        // Payments between accounts: one Prospera linked, one waiting for its other side, and one nobody has linked.
        var card = await scene.AddAccountAsync("Second card", AccountKind.CreditCard, -30_000);
        await scene.Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Card payment", Kind = RecurringKind.Transfer, AccountId = scene.Everyday.Id, OtherAccountId = card.Id, AmountCents = -21_247,
            Frequency = Frequency.Weekly, FirstDue = Scene.Day(new(2026, 12, 11)), MatchText = "Card",
        });
        var linked = await scene.SpendAsync(new(2026, 12, 11), -21_247, "Card 4411", "");
        await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest
            { AccountId = card.Id, Date = Scene.Day(new(2026, 12, 11)), AmountCents = 21_247, Description = "Payment thank you" });
        await scene.SpendAsync(new(2026, 12, 18), -21_247, "Card 9020", "");
        await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest
            { AccountId = card.Id, Date = Scene.Day(new(2026, 12, 18)), AmountCents = 9_900, Description = "Payment thank you" });
        // The loan's page then offers what its bank's notes give.
        var (_, _, noted) = await scene.BankNotesAsync();
        // What a card payment was for: one is waiting, and once shared spending is on another has its purchases.
        var (sams, _) = await scene.SamsCardAsync(daysLater: 13);
        var bought = await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = sams.Id, Date = Scene.Day(new(2026, 12, 22)), AmountCents = -1_234, Description = "Kiosk" });
        await scene.PayCardAsync(sams, new(2026, 12, 23), 21_247);
        var waiting = $"/prospera/settle/payments/{(await scene.PayCardAsync(sams, new(2026, 12, 24), 6_050)).Id}";
        var phone = await scene.SignInAsync(phone: true, colorScheme: ColorScheme.Dark);
        // A file that has gone in, one waiting to be told its account, and one being checked.
        const string rows = "Date,Description,Amount\n24/12/2026,Invented Cafe,-9.00\n";
        await phone.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Csv(rows));
        await phone.ChooseAccountAsync("Everyday");
        await phone.ClickAsync("button:text-is('Import ticked rows')");
        await Assertions.Expect(phone.Locator("h1")).ToHaveTextAsync("Imported");
        var imported = new Uri(phone.Url).AbsolutePath;
        // A shares report that has gone in, one that waits, and one that has nothing new.
        await phone.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Report());
        await phone.ClickAsync("button:text-is('Bring them in')");
        await Assertions.Expect(phone.Locator("h1")).ToHaveTextAsync("Report brought in");
        var brought = new Uri(phone.Url).AbsolutePath;
        await phone.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Report("again.xls"));
        var report = new Uri(phone.Url).AbsolutePath;
        await phone.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Csv(rows, "waiting.csv"));
        var asking = new Uri(phone.Url).AbsolutePath;
        await phone.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Csv("Date,Description,Amount\n25/12/2026,Hardware,-31.00\nnonsense,Bad date,-1.00\n"));
        await phone.ChooseAccountAsync("Everyday");
        // A connected bank: one account with a fetch to look through, one nobody has matched, and a yes that ends soon.
        var (feed, fed, fetched) = await FeedAsync();
        var addresses = AllPages.Addresses($"/prospera/accounts/{scene.Loan.Id}", new Uri(phone.Url).AbsolutePath, envelope, scenario, scene.Holding, waiting, $"/prospera/people/{scene.Alex.Id}", await scene.GoalAsync("Winter power bills"), await scene.ChangeAsync(scenario), $"/prospera/transactions/{linked.Id}", imported,
                $"/prospera/categories/{scene.Category("Groceries")}", $"/prospera/rules/{(await scene.Api.CallAsync<ListRulesResponse>(HttpMethod.Get, "/prospera/v1/rules")).Rules[0].Id}", report,
                $"/prospera/recurring/{pay.Id}/{pay.NextDue.Year:0000}-{pay.NextDue.Month:00}-{pay.NextDue.Day:00}", feed, fed)
            .Concat([fetched, "/prospera/bank-feeds/add?provider=standin", "/prospera/recurring?show=year", "/prospera/categories?view=rules", "/prospera/changes?what=rules", scene.SetAside, "/prospera/accounts?by=goals", scene.Offset + "?became=offset", $"/prospera/accounts/{scene.Shares.Id}", "/prospera/shares/add?kind=already-own", "/prospera/shares/add?kind=sell", $"/prospera/accounts/{scene.Everyday.Id}", $"/prospera/week/settings/accounts/{scene.Everyday.Id}", $"/prospera/week?budget={scene.Alex.Id}", $"/prospera/week?budget={scene.Alex.Id}&view=month", "/prospera/week/starts?starts=Sunday", "/prospera/recurring/add?kind=bill", "/prospera/recurring?show=weeks", "/prospera/recurring?show=all", $"/prospera/forecast?years=30&who={scene.Alex.Id}", "/prospera/forecast?show=balances", "/prospera/forecast?show=worth&people=1", "/prospera/forecast?show=debts", "/prospera/forecast/events?month=2027-01", await scene.GoalAsync("Emergency fund"), await scene.GoalAsync("Trip"), "/prospera/whatif?show=worth", scenario + "?show=worth", scenario + "/changes/add?add=item", "/prospera/whatif/new?start=property", "/prospera/search?q=e", "/prospera/search?q=zebra", $"/prospera/flow?pay={pay.Id}", $"/prospera/flow?account={scene.Everyday.Id}", "/prospera/flow?view=planned", "/prospera/flow?view=categories", $"/prospera/transactions/{bought.Id}", $"/prospera/transactions/{bought.Id}/split", "/prospera/transactions?tick=all", "/prospera/transfers?show=linked", "/prospera/transfers?show=confirmed", "/prospera/transfers?show=unsure", "/prospera/import?show=all",
                $"/prospera/import/{noted.Id}", imported, imported + "?remove=true", asking, brought, brought + "/undo"]).Concat(scene.AccountPanels).ToList();

        // What shared spending would change is seen before it is turned on, and every page then has it.
        var sharing = await scene.Api.CallAsync<SharedSpending>(HttpMethod.Get, "/prospera/v1/sharing");
        var from = new DateOnly(sharing.Earliest.Year, sharing.Earliest.Month, sharing.Earliest.Day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var early = await CheckAsync(await phone.Context.NewPageAsync(), "phone", ["/prospera/settle", $"/prospera/settle/start?from={from}&category={scene.Category("Groceries")}"]);
        var joint = Prospera.Server.Data.BudgetEntity.JointId.ToString();
        await scene.Api.CallAsync<SharedSpending>(HttpMethod.Put, "/prospera/v1/sharing", new SetSharingRequest
        {
            Version = sharing.Version,
            Choice = new() { On = true, From = sharing.Earliest, Categories = { new UsualFor { Id = scene.Category("Groceries"), ForBudgetId = joint } } },
        });

        var payments = (await scene.Api.CallAsync<ListCardPaymentsResponse>(HttpMethod.Get, "/prospera/v1/cardPayments")).Waiting;
        var paid = payments.Single(p => p.AmountCents == 21_247);
        await scene.Api.CallAsync<SettlePurchasesResponse>(HttpMethod.Post, $"/prospera/v1/cardPayments/{paid.Id}:settle", new SettlePurchasesRequest { Version = paid.Version, TransactionIds = { bought.Id } });
        addresses.AddRange([$"/prospera/settle/payments/{paid.Id}", waiting + "?older=true"]);

        // Side by side in several tabs, so the tier stays quick: on a phone in the dark, and on a desktop in the light.
        var desktop = await scene.SignInAsync(colorScheme: ColorScheme.Light);
        var problems = await Task.WhenAll(Enumerable.Range(0, 2 * Tabs).Select(async tab =>
        {
            var (page, on) = tab < Tabs ? (phone, "phone") : (desktop, "desktop");
            return await CheckAsync(await page.Context.NewPageAsync(), on, addresses.Where((_, i) => i % Tabs == tab % Tabs));
        }));

        var found = early.Concat(problems.SelectMany(p => p)).Concat(await scene.OfferedWithoutPermissionAsync(addresses)).Distinct().ToList();
        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));

        async Task<(string Feed, string Account, string Import)> FeedAsync()
        {
            const string at = "/prospera/bank-feeds";
            var into = await scene.AddAccountAsync("Fetched account", AccountKind.Transaction, 0, "4321");
            bank.Accounts["acc-1"] = ("Everyday Example", "00114321", 20_000);
            bank.Accounts["acc-2"] = ("An account at a bank that gives a long name to everything it has", "00118765", 1_000);
            bank.Settled["acc-1"] = [new("p-1", new(2026, 12, 20), 25_000, true, "Transfer in"), new("p-2", new(2026, 12, 21), 5_000, false, "Corner Grocer")];
            bank.Settled["acc-2"] = [];
            var connected = await scene.Api.CallAsync<BankFeed>(HttpMethod.Post, "/prospera/v1/bank-feeds", new CreateBankFeedRequest { Provider = StandInProvider.Id, Values = { ["customer"] = "7", ["token"] = StandInProvider.Token } });
            await scene.Host.Services.FetchDueAsync(TestContext.Current.CancellationToken);
            var one = (await AccountsAsync()).Single(a => a.LastFour == "4321");
            await scene.Api.CallAsync<BankFeedAccount>(HttpMethod.Post, $"/prospera/v1/bank-feed-accounts/{one.Id}:match", new MatchBankFeedAccountRequest { Version = one.Version, AccountId = into.Id });
            await scene.Host.Services.FetchDueAsync(TestContext.Current.CancellationToken);
            return ($"{at}/{connected.Id}", $"{at}/accounts/{one.Id}", $"/prospera/import/{(await AccountsAsync()).Single(a => a.Id == one.Id).WaitingImportId}");

            async Task<IReadOnlyList<BankFeedAccount>> AccountsAsync() => [.. (await scene.Api.CallAsync<ListBankFeedsResponse>(HttpMethod.Get, "/prospera/v1/bank-feeds")).Feeds.SelectMany(f => f.Banks).SelectMany(b => b.Accounts)];
        }

        async Task<List<string>> CheckAsync(IPage page, string on, IEnumerable<string> urls)
        {
            var wrong = new List<string>();
            var (url, opening, isCut) = ("", "", false);
            // The browser is on this machine's network, and drops what it is asking for when that changes, as it does whenever any
            // container here starts or stops. A page is then without a part of it, and a panel opens as a page.
            page.RequestFailed += (_, request) => isCut |= request.Failure == "net::ERR_NETWORK_CHANGED";
            // A page that is itself an error page, as some of these are, is reported too. Anything a page can't load is wrong.
            page.Console += (_, message) => { if (message.Type is "error" or "warning" && !message.Text.StartsWith("Service Worker registration blocked", StringComparison.Ordinal) && !(message.Text.StartsWith("Failed to load resource", StringComparison.Ordinal) && message.Location.StartsWith(scene.Host.BaseUrl + url, StringComparison.Ordinal))) wrong.Add($"{on} {url}: console: {message.Text}"); };
            page.PageError += (_, error) => wrong.Add($"{on} {url}: script: {error}");
            foreach (var each in urls)
            {
                url = each;
                for (var left = 5; ; left--)
                {
                    var (before, tried) = (wrong.Count, new List<string>());
                    (opening, isCut) = ("", false);
                    try
                    {
                        await AddressAsync(tried);
                        if (!isCut || left == 0) break;
                    }
                    catch (Exception e) when (!isCut || left == 0)
                    {
                        throw new InvalidOperationException($"{on} {url}{opening}, at {page.Url}: {e.Message}", e);
                    }
                    catch (Exception) when (isCut)
                    {
                        // Looked at again from the start, as below.
                    }

                    wrong.RemoveRange(before, wrong.Count - before);
                    foreach (var key in tried) opened.TryRemove(key, out _);
                }
            }

            return wrong;

            async Task AddressAsync(List<string> tried)
            {
                await page.GotoAsync(scene.Host.BaseUrl + url);
                await page.FiguresAsync(); // LaterFiguresTests looks at the shapes
                wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{on} {url}: {p}"));
                await page.EvaluateAsync(Checks.OpenEverything);
                wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{on} {url}, open: {p}"));
                wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.NoTooltip)).Select(p => $"{on} {url}: {p}"));
                // Axe looks at the forms open on the phone, and closed on the desktop. It takes seconds over a long table, whose rows are alike.
                if (on == "phone") wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooSmall)).Select(p => $"{on} {url}: too small: {p}"));
                else await page.EvaluateAsync(Checks.CloseEverything);
                await LookAsync("");

                // Each panel that opens from here, once for each shape of address: over the page this time. A panel's own page has nothing to open one over.
                await page.GotoAsync(scene.Host.BaseUrl + url);
                await page.FiguresAsync();
                wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.PopoverOff)).Select(p => $"{on} {url}: popover {p}"));
                foreach (var href in (await page.EvaluateAsync<string[]>("[...document.querySelectorAll('#app:not(:has(#panel)) a[data-panel]')].map(a => a.getAttribute('href'))"))
                    .DistinctBy(ShapeOf).Where(h => ShapeOf(url) != "/prospera/attention" && !page.Url.EndsWith(h, StringComparison.Ordinal) && opened.TryAdd($"{on} {ShapeOf(h)}", true)))
                {
                    tried.Add($"{on} {ShapeOf(href)}");
                    var over = opening = $", panel {ShapeOf(href)}";
                    var link = page.Locator($"#app a[data-panel][href='{href}']").First;
                    await link.EvaluateAsync("a => { for (let fold = a.closest('details'); fold; fold = fold.parentElement.closest('details')) fold.open = true; }");
                    if (await link.EvaluateAsync<string?>("a => a.closest('[popover]')?.id") is { } menu) await page.ClickAsync($"[popovertarget='{menu}']");
                    await link.ClickAsync();
                    await Assertions.Expect(page.Locator("#over[open] #panel[data-kind]")).ToBeVisibleAsync();
                    await Assertions.Expect(page.Locator("#look-ahead [data-quiet]")).ToHaveCountAsync(0);
                    // A tooltip is placed on the screen, so not while the panel is still sliding in.
                    await page.EvaluateAsync("Promise.allSettled(document.getElementById('over').getAnimations().map(a => a.finished))");
                    await page.EvaluateAsync(Checks.OpenEverything);
                    wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{on} {url}{over}: {p}"));
                    wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.NoTooltip)).Select(p => $"{on} {url}{over}: {p}"));
                    wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.PopoverOff)).Select(p => $"{on} {url}{over}: popover {p}"));
                    if (on == "phone") wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooSmall)).Select(p => $"{on} {url}{over}: too small: {p}"));
                    await LookAsync(over);
                    await page.Keyboard.PressAsync("Escape");
                    await Assertions.Expect(page.Locator("#over[open]")).ToHaveCountAsync(0);
                    await Assertions.Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + url);
                    if (await page.EvaluateAsync<bool>("document.activeElement === document.body")) wrong.Add($"{on} {url}{over}: focus isn't back on its link");
                }
            }

            async Task LookAsync(string over)
            {
                await page.EvaluateAsync(Checks.Shorten);
                // Half faded in, nothing has its own colours.
                await page.EvaluateAsync("Promise.allSettled(document.getAnimations().filter(a => a.effect.getComputedTiming().iterations !== Infinity).map(a => a.finished))");
                var axe = await page.RunAxe(new AxeRunOptions { ResultTypes = [ResultType.Violations] });
                Assert.NotEmpty(axe.Passes);
                wrong.AddRange(axe.Violations.Select(v => $"{on} {url}{over}: {v.Id}: {v.Help}: {string.Join(" | ", v.Nodes.Take(3).Select(n => n.Html))}"));
            }
        }
    }

    /// <summary>An address without its query, and with any id or date left open: /people/…/rename.</summary>
    private static string ShapeOf(string href) => System.Text.RegularExpressions.Regex.Replace(href.Split('?', '#')[0], "[0-9a-f]{8}-[0-9a-f-]{27}|[0-9]{4}-[0-9]{2}-[0-9]{2}", "…");
}
