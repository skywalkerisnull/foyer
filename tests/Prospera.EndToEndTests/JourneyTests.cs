using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>What the two people came to do, from start to finish in a browser. Every name and amount is invented.</summary>
[Collection(E2eCollection.Name)]
public partial class JourneyTests(E2eFixture fixture)
{
    // Letters only: an import masks long runs of digits, which could be an account number.
    private readonly string tag = new(Random.Shared.GetItems("abcdefghijklmnopqrstuvwxyz".AsSpan(), 10));

    [Fact]
    public async Task First_sign_in_ends_at_a_net_worth()
    {
        var page = await fixture.SignInAsync("alex-" + tag, choose: false);
        await page.GetByLabel("I'm new").CheckAsync();
        await page.ClickAsync("button:text-is('Continue')");
        await page.WaitForURLAsync(fixture.BaseUrl + "/");

        await AddAccountAsync(page, "Everyday " + tag, "1000.00");
        await AddAccountAsync(page, "Card " + tag, "250.00", "CreditCard");
        await page.GetByRole(AriaRole.Link, new() { Name = "Overview", Exact = true }).First.ClickAsync();

        // Other tests' people are in the same household, so only this person's figures are known.
        var mine = page.Locator(".person-figure", new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = "alex-" + tag }) });
        await Assertions.Expect(mine.Locator(".big")).ToHaveTextAsync("$750.00");
        await Assertions.Expect(mine.Locator("dd").Nth(0)).ToHaveTextAsync("$1,000.00");
        await Assertions.Expect(mine.Locator("dd").Nth(1)).ToContainTextAsync("$250.00");
        await Assertions.Expect(page.Locator(".networth-total")).ToContainTextAsync("$");
        await mine.Locator("dd a").Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator(".account-name")).ToHaveTextAsync(["Card " + tag]);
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
            """);
        Assert.Equal("Check before importing", await page.Locator("h1").InnerTextAsync());
        await Assertions.Expect(page.Locator(".imp-desc").First).ToContainTextAsync("CARD PURCHASE");

        await page.ClickAsync("summary:text-is('Change columns')");
        await page.GetByLabel("Description", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Label = "Column 3: Merchant" });
        await page.ClickAsync("button:text-is('Update preview')");
        await Assertions.Expect(page.Locator(".imp-desc", new() { HasText = "Corner Store " + tag })).ToBeVisibleAsync();
        await page.Locator(".imp", new() { HasText = "Bus Fares" }).GetByRole(AriaRole.Checkbox).UncheckAsync();
        await page.ClickAsync("button:text-is('Import ticked rows')");

        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Imported");
        await Assertions.Expect(page.Locator(".notice")).ToContainTextAsync($"1 transaction saved to Everyday {tag}.");
        await page.ClickAsync("a:text-is('Categorise them')");
        await Assertions.Expect(page.Locator(".tx-desc")).ToHaveTextAsync(["Corner Store " + tag]);
        await page.GotoAsync(fixture.BaseUrl + "/accounts");
        await Assertions.Expect(page.Locator(".account", new() { HasText = "Everyday " + tag })).ToContainTextAsync("$80.00");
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
        await north.GetByText("Choose category").ClickAsync();
        await north.GetByRole(AriaRole.Button, new() { Name = "Groceries", Exact = true }).ClickAsync();

        await page.ClickAsync("summary:text-is('Make a rule')");
        var offer = page.Locator(".tx-offer");
        await offer.GetByLabel("Description contains").FillAsync("Corner Store " + tag);
        await offer.GetByLabel("Run all rules now").CheckAsync();
        await offer.GetByRole(AriaRole.Button, new() { Name = "Add rule" }).ClickAsync();

        await Assertions.Expect(page.Locator(".notice", new() { HasText = "Rule added." })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".tx", new() { HasText = $"{tag} South" }).Locator(".tx-cat")).ToContainTextAsync("Groceries by a rule");
        await Assertions.Expect(page.Locator(".tx", new() { HasText = "Bus Fares" }).Locator(".tx-cat")).ToContainTextAsync("Choose category");
        await page.GotoAsync(fixture.BaseUrl + "/categories");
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
            await page.GotoAsync(fixture.BaseUrl + "/people");
            await page.ClickAsync("summary:has-text('Add person')");
            await page.Locator("form[action='/people/add'] input[name=display_name]").FillAsync(name + tag);
            await page.Locator("form[action='/people/add'] button").ClickAsync();
            await Assertions.Expect(page.Locator(".list strong", new() { HasText = name + tag })).ToBeVisibleAsync();
        }

        var newcomer = await fixture.SignInAsync($"newcomer-{tag}", width: 390, height: 844, choose: false);
        Assert.StartsWith(fixture.BaseUrl + "/choose", newcomer.Url, StringComparison.Ordinal);
        Assert.Empty(await newcomer.EvaluateAsync<string[]>(TooWide));

        var account = $"Everyday spending and household bills {tag}";
        await AddAccountAsync(page, account, "1234567.89");
        const string file = "Date,Description,Amount\n03/02/2026,A VERY LONG MERCHANT NAME PTY LTD CARD PURCHASE SOMEWHERE FAR AWAY,-1234567.89\n04/02/2026,Unbroken0123456789012345678901234567890123456789,-5.50\n";
        await UploadAsync(page, account, file);
        await page.ClickAsync("button:text-is('Import ticked rows')");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Imported");
        var imported = page.Url;
        await UploadAsync(page, account, file + "nonsense,Bad date,-1.00\n05/02/2026,Another,-7.00\n");
        var draft = page.Url;
        await page.GotoAsync(fixture.BaseUrl + "/accounts");
        await page.Locator(".account", new() { HasText = account }).ClickAsync();
        await page.WaitForURLAsync("**/accounts/*");

        // Each @page there is (/choose, seen above, sends on anyone already linked), so a new one is covered without being listed. One with a parameter needs an address here.
        var addresses = new Dictionary<string, string>
        {
            ["/accounts/{id:guid}"] = page.Url,
            ["/import/{id:guid}"] = draft,
            ["/error/{Status:int}"] = "/error/404",
        };
        var urls = typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)
            .Where(t => t != "/choose").Select(t => addresses.GetValueOrDefault(t, t)).Append(imported).Append("/no-such-page").ToList();

        Assert.DoesNotContain(urls, u => u.Contains('{', StringComparison.Ordinal));
        // Signing in needs Secure cookies, which WebKit won't keep from http://localhost, so it is given Chromium's.
        var webKit = await fixture.WebKit.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 }, IsMobile = true, HasTouch = true });
        await webKit.AddCookiesAsync((await page.Context.CookiesAsync()).Select(c => new Cookie { Name = c.Name, Value = c.Value, Domain = c.Domain, Path = c.Path, Secure = false }));
        var problems = new List<string>();
        foreach (var (browser, tab) in new[] { ("Chromium", page), ("WebKit", await webKit.NewPageAsync()) })
        {
            foreach (var url in urls)
            {
                var address = url.StartsWith('/') ? fixture.BaseUrl + url : url;
                await tab.GotoAsync(address);
                Assert.StartsWith(fixture.BaseUrl, tab.Url, StringComparison.Ordinal);
                problems.AddRange((await tab.EvaluateAsync<string[]>(TooWide)).Select(p => $"{browser} {url}: {p}"));
                await tab.EvaluateAsync("document.querySelectorAll('main details').forEach(d => d.open = true)");
                problems.AddRange((await tab.EvaluateAsync<string[]>(TooWide)).Select(p => $"{browser} {url}, forms open: {p}"));
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>The page if it is wider than the phone, and each control that sticks out of its column, form or panel.</summary>
    private const string TooWide = """
        () => {
            const found = document.documentElement.scrollWidth > 390 ? [`the page is ${document.documentElement.scrollWidth} wide, with ${[...document.querySelectorAll('body *')]
                .filter(e => e.checkVisibility() && e.getBoundingClientRect().right > 390).map(e => e.tagName + '.' + e.classList).slice(0, 5)}`] : [];
            for (const control of document.querySelectorAll('main :is(input, select, textarea):not([type=hidden], .visually-hidden)')) {
                if (!control.checkVisibility()) continue;
                const box = control.getBoundingClientRect();
                for (let around = control.parentElement; around; around = around.parentElement) {
                    if (!around.matches('.field, .reveal-body, .panel, main')) continue;
                    const edge = around.getBoundingClientRect();
                    if (box.left < edge.left - 1 || box.right > edge.right + 1) {
                        found.push(`${control.name || control.id} sticks out of ${around.className || 'main'}`);
                        break;
                    }
                }
            }
            return found;
        }
        """;

    /// <summary>An everyday account of the person signed in alone, open since 1 January 2026.</summary>
    private async Task AddAccountAsync(IPage page, string name, string balance, string kind = "Transaction")
    {
        await page.GotoAsync(fixture.BaseUrl + "/accounts");
        // The first account's form is already open.
        if (await page.Locator("summary:has-text('Add account')").CountAsync() > 0) await page.ClickAsync("summary:has-text('Add account')");
        var form = page.Locator("form[action='/accounts/add']");
        await form.Locator("input[name=name]").FillAsync(name);
        await form.Locator("select[name=kind]").SelectOptionAsync(kind);
        await form.Locator("input[name=opening_date]").FillAsync("2026-01-01");
        await form.Locator("input[name=opening_balance_cents]").FillAsync(balance);
        // Each person comes before any shared choice that names them too.
        await form.Locator("label.check", new() { HasText = "alex-" + tag }).First.ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Add account" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1", new() { HasText = name }).Or(page.Locator(".account", new() { HasText = name })).First).ToBeVisibleAsync();
    }

    private async Task UploadAsync(IPage page, string account, string csv)
    {
        await page.GotoAsync(fixture.BaseUrl + "/import");
        await page.GetByLabel("Account", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Label = account });
        await page.GetByLabel("File", new() { Exact = true }).SetInputFilesAsync(new FilePayload { Name = "bank.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(csv) });
        await page.ClickAsync("button:text-is('Upload and check')");
        await page.WaitForURLAsync(Draft());
    }

    [GeneratedRegex("/import/[0-9a-f-]{36}")]
    private static partial Regex Draft();
}
