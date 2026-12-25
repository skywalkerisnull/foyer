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
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_category_chosen_once_becomes_a_rule_for_the_rest(bool javaScript)
    {
        var page = await fixture.SignInAsync($"alex-{tag}", javaScript);
        await AddAccountAsync(page, "Everyday " + tag, "100.00");
        await UploadAsync(page, "Everyday " + tag, $"""
            Date,Description,Amount
            03/02/2026,Corner Store {tag} North,-20.00
            04/02/2026,Corner Store {tag} South,-31.00
            05/02/2026,Bus Fares {tag},-5.50
            """);
        await page.ClickAsync("button:text-is('Import ticked rows')");
        await page.ClickAsync("a:text-is('Categorise them')");
        await page.GotoAsync(page.Url.Replace("&uncategorised=true", "", StringComparison.Ordinal));

        var north = page.Locator(".tx", new() { HasText = $"{tag} North" });
        await north.GetByText("Choose category").ClickAsync();
        if (javaScript)
        {
            await north.GetByRole(AriaRole.Button, new() { Name = "Groceries", Exact = true }).ClickAsync();
        }
        else
        {
            // Without a script the row opens as a form that has every field.
            await north.GetByLabel("Category").SelectOptionAsync(new SelectOptionValue { Label = "Groceries" });
            await north.Locator("form", new() { HasText = "Category" }).GetByRole(AriaRole.Button).First.ClickAsync();
        }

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

    [Fact]
    public async Task No_page_scrolls_sideways_on_a_phone()
    {
        var page = await fixture.SignInAsync($"alex-{tag}", width: 390, height: 844);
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

        // Each @page there is, so a new one is covered without being listed. One with a parameter needs an address here.
        var addresses = new Dictionary<string, string>
        {
            ["/accounts/{id:guid}"] = page.Url,
            ["/import/{id:guid}"] = draft,
            ["/error/{Status:int}"] = "/error/404",
        };
        var urls = typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)
            .Select(t => addresses.GetValueOrDefault(t, t)).Append(imported).Append("/no-such-page").ToList();

        Assert.DoesNotContain(urls, u => u.Contains('{', StringComparison.Ordinal));
        var tooWide = new List<string>();
        foreach (var url in urls)
        {
            await page.GotoAsync(url.StartsWith('/') ? fixture.BaseUrl + url : url);
            if (await WidthAsync(page) > 390) tooWide.Add(url);
            await page.EvaluateAsync("document.querySelectorAll('main details').forEach(d => d.open = true)");
            if (await WidthAsync(page) > 390) tooWide.Add(url + " with its forms open");
        }

        Assert.Empty(tooWide);
    }

    private static Task<int> WidthAsync(IPage page) => page.EvaluateAsync<int>("document.documentElement.scrollWidth");

    /// <summary>An everyday account of the person signed in alone, open since 1 January 2026.</summary>
    private async Task AddAccountAsync(IPage page, string name, string balance)
    {
        await page.GotoAsync(fixture.BaseUrl + "/accounts");
        // The first account's form is already open.
        if (await page.Locator("summary:has-text('Add account')").CountAsync() > 0) await page.ClickAsync("summary:has-text('Add account')");
        var form = page.Locator("form[action='/accounts/add']");
        await form.Locator("input[name=name]").FillAsync(name);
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
