using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>What the two people came to do, from start to finish in a browser. Every name and amount is invented.</summary>
public class JourneyTests(E2eFixture fixture)
{
    // Letters only: an import masks long runs of digits, which could be an account number.
    private readonly string tag = new(Random.Shared.GetItems("abcdefghijklmnopqrstuvwxyz".AsSpan(), 10));

    [Fact]
    public async Task First_sign_in_ends_at_a_net_worth()
    {
        var page = await fixture.SignInAsync("alex-" + tag, choose: false);
        await page.GetByLabel("I'm new").CheckAsync();
        await page.ClickAsync("button:text-is('Continue')");
        await page.WaitForURLAsync(fixture.BaseUrl + E2eHost.Overview);

        await AddAccountAsync(page, "Everyday " + tag, "1000.00");
        await AddAccountAsync(page, "Card " + tag, "250.00", "CreditCard");
        await page.GetByRole(AriaRole.Link, new() { Name = "Home", Exact = true }).First.ClickAsync();

        // Other tests' people are in the same household, so only this person's figures are known.
        await Assertions.Expect(page.Locator(".home-worth")).ToContainTextAsync("$");
        await page.Locator(".home-worth").ClickAsync();
        var mine = page.Locator("#over .part", new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = "alex-" + tag }) });
        await Assertions.Expect(mine.Locator(".part-head a")).ToHaveTextAsync("$750.00");
        await Assertions.Expect(mine.Locator("dd").Nth(0)).ToHaveTextAsync("$1,000.00");
        await Assertions.Expect(mine.Locator("dd").Nth(1)).ToContainTextAsync("$250.00");
        await Assertions.Expect(page.Locator("#over .networth-total")).ToContainTextAsync("$");
        await mine.Locator("dd a").Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator(".acc-cols .row-name")).ToHaveTextAsync(["Card " + tag]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_is_imported_after_changing_what_a_column_holds(bool javaScript)
    {
        var page = await fixture.SignInAsync($"alex-{tag}", javaScript);
        await AddAccountAsync(page, "Everyday " + tag, "100.00");
        await UploadAsync(page, "Everyday " + tag, $"""
            Date,Description,Merchant,Amount
            03/02/2026,CARD PURCHASE 001,Corner Store {tag},-20.00
            04/02/2026,CARD PURCHASE 002,Bus Fares {tag},-5.50
            """, javaScript);
        Assert.Equal("Check before importing", await page.Locator("h1").InnerTextAsync());
        await Assertions.Expect(page.Locator(".imp-desc").First).ToContainTextAsync("CARD PURCHASE");

        await page.ClickAsync("a:text-is('Change columns')");
        await page.GetByLabel("Description", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Label = "Column 3: Merchant" });
        await page.ClickAsync("button:text-is('Update preview')");
        await Assertions.Expect(page.Locator(".imp-desc", new() { HasText = "Corner Store " + tag })).ToBeVisibleAsync();
        await page.Locator(".imp", new() { HasText = "Bus Fares" }).GetByRole(AriaRole.Checkbox).UncheckAsync();
        await page.ClickAsync("button:text-is('Import ticked rows')");

        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Imported");
        await Assertions.Expect(page.Locator("main .notice", new() { HasText = $"1 transaction saved to Everyday {tag}." })).ToBeVisibleAsync();
        await page.ClickAsync("a:text-is('Categorise them')");
        await Assertions.Expect(page.Locator(".tx-desc")).ToHaveTextAsync(["Corner Store " + tag]);
        await page.GotoAsync(fixture.BaseUrl + "/prospera/accounts");
        await Assertions.Expect(page.Locator(".acc-cols li", new() { HasText = "Everyday " + tag })).ToContainTextAsync("$80.00");
    }

    [Fact]
    public async Task A_category_chosen_once_becomes_a_rule_for_the_rest()
    {
        var page = await fixture.SignInAsync($"alex-{tag}");
        await AddAccountAsync(page, "Everyday " + tag, "100.00");
        await UploadAsync(page, "Everyday " + tag, $"""
            Date,Description,Amount
            03/02/2026,Corner Store {tag} North,-20.00
            04/02/2026,Corner Store {tag} South,-31.00
            05/02/2026,Bus Fares {tag},-5.50
            """);
        await page.ClickAsync("button:text-is('Import ticked rows')");
        await page.ClickAsync("a:text-is('Categorise them')");
        await page.WaitForURLAsync("**/transactions?*");
        await page.GotoAsync(page.Url.Replace("&uncategorised=true", "", StringComparison.Ordinal));

        var north = page.Locator(".tx", new() { HasText = $"{tag} North" });
        await north.GetByRole(AriaRole.Button, new() { Name = "Choose category" }).ClickAsync();
        await north.GetByRole(AriaRole.Button, new() { Name = "Groceries", Exact = true }).ClickAsync();

        await north.GetByRole(AriaRole.Link, new() { Name = "Make a rule" }).ClickAsync();
        var offer = page.Locator("#panel");
        await offer.GetByLabel("Description contains").FillAsync("Corner Store " + tag);
        await offer.GetByLabel("Run all rules now").CheckAsync();
        await offer.GetByRole(AriaRole.Button, new() { Name = "Add rule" }).ClickAsync();

        await Assertions.Expect(page.Locator("#prospera-said")).ToContainTextAsync("Rule added. Your rules gave 1 transaction a category.");
        await Assertions.Expect(page.Locator(".tx", new() { HasText = $"{tag} South" }).Locator(".tx-cat")).ToContainTextAsync("Groceries by a rule");
        await Assertions.Expect(page.Locator(".tx", new() { HasText = "Bus Fares" }).Locator(".tx-cat")).ToContainTextAsync("Choose");
        await page.GotoAsync(fixture.BaseUrl + "/prospera/categories?view=rules");
        await Assertions.Expect(page.Locator("#rules li", new() { HasText = $"Corner Store {tag}" })).ToContainTextAsync("Groceries");
    }

    /// <summary>
    /// Every page with its forms open, in Chromium and in WebKit. This doesn't stand in for a real iPhone: iOS sizes some
    /// controls itself, date fields above all, and neither browser here does that. Look at new forms on a phone too.
    /// </summary>
    [Fact]
    public async Task No_page_scrolls_sideways_on_a_phone()
    {
        var page = await fixture.SignInAsync($"alex-{tag}", width: 390, height: 844);
        foreach (var name in new[] { "Maximiliana Featherstonehaugh ", "Bartholomewchristopherfeatherstonehaughs " })
        {
            await page.GotoAsync(fixture.BaseUrl + "/prospera/people");
            await page.OpenPanelAsync("Add person");
            await page.Locator("form[action='/prospera/people/add'] input[name=display_name]").FillAsync(name + tag);
            await page.Locator("form[action='/prospera/people/add'] button").ClickAsync();
            await Assertions.Expect(page.Locator(".rows strong", new() { HasText = name + tag })).ToBeVisibleAsync();
        }

        var person = (await page.GetAttributeAsync("main a[href$='/rename']", "href"))![..^"/rename".Length];

        var newcomer = await fixture.SignInAsync($"newcomer-{tag}", width: 390, height: 844, choose: false);
        Assert.StartsWith(fixture.BaseUrl + "/prospera/choose", newcomer.Url, StringComparison.Ordinal);
        Assert.Empty(await newcomer.EvaluateAsync<string[]>(Checks.TooWide));

        var account = $"Everyday spending and household bills {tag}";
        await AddAccountAsync(page, account, "1234567.89");
        const string file = "Date,Description,Amount\n03/02/2026,A VERY LONG MERCHANT NAME PTY LTD CARD PURCHASE SOMEWHERE FAR AWAY,-1234567.89\n04/02/2026,Unbroken0123456789012345678901234567890123456789,-5.50\n";
        await UploadAsync(page, account, file);
        await page.ClickAsync("button:text-is('Import ticked rows')");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Imported");
        var imported = page.Url;
        await UploadAsync(page, account, file + "nonsense,Bad date,-1.00\n05/02/2026,Another,-7.00\n");
        var draft = page.Url;
        await page.GotoAsync(fixture.BaseUrl + "/prospera/transactions?text=merchant");
        var transaction = (await page.GetAttributeAsync(".tx-desc", "href"))!.Split('?')[0];
        await page.GotoAsync(fixture.BaseUrl + "/prospera/accounts");
        await page.Locator("main .row-name", new() { HasText = account }).First.ClickAsync();
        await page.WaitForURLAsync("**/accounts/*-*");

        var accountPage = page.Url;
        await page.GotoAsync(fixture.BaseUrl + "/prospera/week");
        await page.Locator("#main").GetByRole(AriaRole.Link, new() { Name = "alex-" + tag }).ClickAsync();
        await page.OpenPanelAsync("Add envelope");
        var adding = page.Locator("form[action^='/prospera/week/add']");
        await adding.GetByLabel("Name", new() { Exact = true }).FillAsync("Householdgoodsandgroceriesandeverythingelse " + tag);
        await adding.GetByLabel("Each week").FillAsync("1234567.89");
        await adding.GetByLabel("Groceries", new() { Exact = true }).CheckAsync();
        await adding.GetByRole(AriaRole.Button, new() { Name = "Add envelope" }).ClickAsync();
        await page.Locator(".envs .row-name").First.ClickAsync();
        await page.WaitForURLAsync("**/week/envelopes/*");
        var envelopePage = page.Url;

        await page.GotoAsync(fixture.BaseUrl + "/prospera/goals/add");
        await page.GetByLabel("Account or envelope").SelectOptionAsync(new Uri(accountPage).Segments[^1]);
        await page.GetByLabel("What is it for?").FillAsync("Agoalwithalongunbrokennamethatgoeson " + tag);
        await page.GetByLabel("Amount").FillAsync("9999999.99");
        await page.ClickAsync("button:text-is('Add goal')");
        await page.GetByRole(AriaRole.Link, new() { Name = "Agoalwithalongunbrokennamethatgoeson " + tag }).ClickAsync();
        await page.WaitForURLAsync("**/goals/*-*");
        var goal = page.Url;

        await page.GotoAsync(fixture.BaseUrl + "/prospera/whatif/add");
        await page.Locator("form[action^='/prospera/whatif/add'] input[name=name]").FillAsync(new string('w', 40) + tag);
        await page.ClickAsync("button:text-is('Create what-if')");
        await page.WaitForURLAsync("**/whatif/*-*"); // not /whatif/add, where it is already
        var whatIf = page.Url;
        await page.GotoAsync(whatIf + "/changes/add?add=rates");
        try
        {
            await page.ClickAsync("button:text-is('Add change')");
        }
        catch (TimeoutException e)
        {
            // Seen once, on 27 December 2026, and never explained: what was there instead of the form?
            throw new InvalidOperationException($"No form at {page.Url}, but: {await page.Locator("body").InnerTextAsync()}", e);
        }

        var change = await page.Locator(".change-rows a").First.GetAttributeAsync("href");

        await page.GotoAsync(fixture.BaseUrl + "/prospera/shares");
        await page.Locator("main a[href='/prospera/shares/account/add']").First.ClickAsync();
        await page.Locator("form[action^='/prospera/shares/account/add']").GetByLabel("Name", new() { Exact = true }).FillAsync("Shareswithalongunbrokenname " + tag);
        await page.Locator("form[action^='/prospera/shares/account/add'] label.check", new() { HasText = "alex-" + tag }).First.ClickAsync();
        await page.ClickAsync("button:text-is('Add account')");
        await page.WaitForURLAsync("**/shares/add*");
        await page.GetByLabel("Units").FillAsync("99999.12345678");
        await page.GetByLabel("Code").FillAsync("LONGCODE" + tag[..8]);
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Afundwithalongunbrokennamethatgoeson " + tag);
        await page.GetByLabel("What they cost").FillAsync("1234567.89");
        await page.ClickAsync("button:text-is('Add holding')");
        await page.WaitForURLAsync("**/shares/*-*/*-*");
        var holding = page.Url;

        await page.GotoAsync(fixture.BaseUrl + "/prospera/categories");
        await page.OpenPanelAsync("Add category");
        await page.Locator("#panel").GetByLabel("Name", new() { Exact = true }).FillAsync(new string('c', 40) + tag);
        await page.Locator("#panel").GetByLabel("Group").FillAsync("Agroupwithalongunbrokennamethatgoeson" + tag[..8]);
        await page.ClickAsync("#panel button:text-is('Add category')");
        var added = page.Locator(".cat-names a", new() { HasText = tag });
        await Assertions.Expect(added).ToBeVisibleAsync();
        var category = (await added.GetAttributeAsync("href"))![..^"/edit".Length];
        await page.GotoAsync(fixture.BaseUrl + "/prospera/categories?view=rules");
        await page.OpenPanelAsync("Add rule");
        await page.Locator("#panel").GetByLabel("Description contains").FillAsync("Unbroken" + new string('r', 60) + tag);
        await page.Locator("#panel").GetByLabel("Use this category").SelectOptionAsync(category["/prospera/categories/".Length..]);
        await page.ClickAsync("#panel button:text-is('Add rule')");
        var ruled = page.Locator("#rules a.row-name", new() { HasText = tag });
        await Assertions.Expect(ruled.Last).ToBeVisibleAsync();
        var rule = (await ruled.Last.GetAttributeAsync("href"))!.Split("/edit")[0];

        await page.ChooseFileAsync(fixture.BaseUrl, Uploads.Report());
        var report = new Uri(page.Url).AbsolutePath;

        // Shared spending is off here, so no card payment has a page. PageCheckTests looks at that one.
        var urls = AllPages.Addresses(accountPage, draft, envelopePage, whatIf, holding, "/prospera/settle", person, goal, change![..change!.LastIndexOf('/')], transaction, new Uri(imported).AbsolutePath, category, rule, report).Append(imported).Append("/prospera/categories?view=rules").ToList();
        // Signing in needs Secure cookies, which WebKit won't keep from http://localhost, so it is given Chromium's.
        var webKit = await fixture.WebKit.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 }, IsMobile = true, HasTouch = true });
        await webKit.AddCookiesAsync((await page.Context.CookiesAsync()).Select(c => new Cookie { Name = Foyer.Tests.PlainCookies.Name(c.Name), Value = c.Value, Domain = c.Domain, Path = c.Path, Secure = false }));
        var problems = new List<string>();
        foreach (var (browser, tab) in new[] { ("Chromium", page), ("WebKit", await webKit.NewPageAsync()) })
        {
            foreach (var url in urls)
            {
                var address = url.StartsWith('/') ? fixture.BaseUrl + url : url;
                await tab.GotoAsync(address);
                await tab.FiguresAsync();
                Assert.StartsWith(fixture.BaseUrl, tab.Url, StringComparison.Ordinal);
                problems.AddRange((await tab.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{browser} {url}: {p}"));
                await tab.EvaluateAsync(Checks.OpenEverything);
                problems.AddRange((await tab.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{browser} {url}, forms open: {p}"));
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>An everyday account of the person signed in alone, open since 1 January 2026.</summary>
    private async Task AddAccountAsync(IPage page, string name, string balance, string kind = "Transaction")
    {
        await page.GotoAsync(fixture.BaseUrl + "/prospera/accounts");
        await page.Locator("a[href='/prospera/accounts/add']").First.ClickAsync();
        var form = page.Locator("form[action='/prospera/accounts/add']");
        await form.Locator("input[name=name]").FillAsync(name);
        await form.Locator("select[name=kind]").SelectOptionAsync(kind);
        await form.Locator("input[name=opening_date]").FillAsync("2026-01-01");
        await form.Locator("input[name=opening_balance_cents]").FillAsync(balance);
        // Each person comes before any shared choice that names them too.
        await form.Locator("label.check", new() { HasText = "alex-" + tag }).First.ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Add account" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1", new() { HasText = name })).ToBeVisibleAsync();
    }

    private async Task UploadAsync(IPage page, string account, string csv, bool javaScript = true)
    {
        await page.ChooseFileAsync(fixture.BaseUrl, Uploads.Csv(csv), javaScript);
        await page.ChooseAccountAsync(account);
    }
}
