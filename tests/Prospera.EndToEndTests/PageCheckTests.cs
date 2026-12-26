using System.Text;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>
/// Every page of a household with everything set up, with its forms open: nothing sideways, nothing in the console, nothing that
/// axe finds, and on a phone nothing too small to tap. JourneyTests looks at sideways scrolling with long names, and in WebKit.
/// </summary>
public sealed class PageCheckTests(E2eFixture fixture)
{
    private const int Tabs = 4;

    [Fact]
    public async Task Every_page_is_in_order()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var (envelope, scenario) = await scene.SetUpAsync();
        // Payments between accounts: one Prospera linked, one waiting for its other side, and one nobody has linked.
        var card = await scene.AddAccountAsync("Second card", AccountKind.CreditCard, -30_000);
        await scene.Api.CallAsync<RecurringItem>(HttpMethod.Post, "/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Card payment", Kind = RecurringKind.Transfer, AccountId = scene.Everyday.Id, OtherAccountId = card.Id, AmountCents = -21_247,
            Frequency = Frequency.Weekly, FirstDue = Scene.Day(new(2026, 12, 11)), MatchText = "Card",
        });
        await scene.SpendAsync(new(2026, 12, 11), -21_247, "Card 4411", "");
        await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/v1/transactions", new CreateTransactionRequest
            { AccountId = card.Id, Date = Scene.Day(new(2026, 12, 11)), AmountCents = 21_247, Description = "Payment thank you" });
        await scene.SpendAsync(new(2026, 12, 18), -21_247, "Card 9020", "");
        await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/v1/transactions", new CreateTransactionRequest
            { AccountId = card.Id, Date = Scene.Day(new(2026, 12, 18)), AmountCents = 9_900, Description = "Payment thank you" });
        var phone = await scene.SignInAsync(phone: true, colorScheme: ColorScheme.Dark);
        await phone.GotoAsync(scene.Host.BaseUrl + "/import");
        await phone.GetByLabel("Account", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Label = "Everyday" });
        await phone.GetByLabel("File", new() { Exact = true }).SetInputFilesAsync(
            new FilePayload { Name = "bank.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes("Date,Description,Amount\n25/12/2026,Hardware,-31.00\nnonsense,Bad date,-1.00\n") });
        await phone.ClickAsync("button:text-is('Upload and check')");
        await phone.WaitForURLAsync("**/import/*-*");
        var addresses = AllPages.Addresses($"/accounts/{scene.Loan.Id}", new Uri(phone.Url).AbsolutePath, envelope, scenario)
            .Concat([scene.SetAside, "/accounts?by=goals", $"/accounts/{scene.Everyday.Id}", $"/week?budget={scene.Alex.Id}", $"/week?budget={scene.Alex.Id}&view=month", "/recurring?add=bill", $"/forecast?years=30&who={scene.Alex.Id}", "/search?q=e", "/search?q=zebra"]).ToList();

        // Side by side in several tabs, so the tier stays quick: on a phone in the dark, and on a desktop in the light.
        var desktop = await scene.SignInAsync(colorScheme: ColorScheme.Light);
        var problems = await Task.WhenAll(Enumerable.Range(0, 2 * Tabs).Select(async tab =>
        {
            var (page, on) = tab < Tabs ? (phone, "phone") : (desktop, "desktop");
            return await CheckAsync(await page.Context.NewPageAsync(), on, addresses.Where((_, i) => i % Tabs == tab % Tabs));
        }));

        var found = problems.SelectMany(p => p).Distinct().ToList();
        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));

        async Task<List<string>> CheckAsync(IPage page, string on, IEnumerable<string> urls)
        {
            var wrong = new List<string>();
            var url = "";
            // A page that is itself an error page, as some of these are, is reported too. Anything a page can't load is wrong.
            page.Console += (_, message) => { if (message.Type is "error" or "warning" && !(message.Text.StartsWith("Failed to load resource", StringComparison.Ordinal) && message.Location.StartsWith(scene.Host.BaseUrl + url, StringComparison.Ordinal))) wrong.Add($"{on} {url}: console: {message.Text}"); };
            page.PageError += (_, error) => wrong.Add($"{on} {url}: script: {error}");
            foreach (var each in urls)
            {
                url = each;
                await page.GotoAsync(scene.Host.BaseUrl + url);
                wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{on} {url}: {p}"));
                await page.EvaluateAsync(Checks.OpenEverything);
                wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooWide)).Select(p => $"{on} {url}, open: {p}"));
                // Axe looks at the forms open on the phone, and closed on the desktop. It takes seconds over a long table, whose rows are alike.
                if (on == "phone") wrong.AddRange((await page.EvaluateAsync<string[]>(Checks.TooSmall)).Select(p => $"{on} {url}: too small: {p}"));
                else await page.EvaluateAsync(Checks.CloseEverything);
                await page.EvaluateAsync(Checks.Shorten);
                var axe = await page.RunAxe(new AxeRunOptions { ResultTypes = [ResultType.Violations] });
                Assert.NotEmpty(axe.Passes);
                wrong.AddRange(axe.Violations.Select(v => $"{on} {url}: {v.Id}: {v.Help}: {string.Join(" | ", v.Nodes.Take(3).Select(n => n.Html))}"));
            }

            return wrong;
        }
    }
}
