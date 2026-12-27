using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>From a rough forecast to a better one, by following what it asks for.</summary>
public sealed class ForecastJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Each_detail_asked_for_changes_the_forecast(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var page = await scene.SignInAsync(javaScript, phone);
        await page.Locator("nav.tabs a", new() { HasText = "Plan" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Forecast", Exact = true }).Locator("visible=true").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Debts", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("No interest is shown for Home loan")).ToBeVisibleAsync();
        var rough = await WorthAsync();
        var next = page.Locator(javaScript ? "#over #panel" : "main #panel");
        await AskedForAsync();

        // The loan comes first. Its form is open, and saving comes back for the next detail.
        await Assertions.Expect(next.Locator("h2").First).ToHaveTextAsync("Home loan");
        await next.GetByRole(AriaRole.Link, new() { Name = "Add its rate and term" }).ClickAsync();
        var loan = next.Locator("form").First;
        await loan.GetByLabel("Interest rate now").FillAsync("5.84%");
        await loan.GetByLabel("Must be paid off by").FillAsync("2050-06-30");
        await loan.GetByLabel("Next repayment").FillAsync("2027-01-01");
        await loan.GetByLabel("Repaid from").SelectOptionAsync(new SelectOptionValue { Label = "Everyday" });
        await loan.GetByRole(AriaRole.Button, new() { Name = "Save details" }).ClickAsync();
        await page.WaitForURLAsync(scene.Host.BaseUrl + "/prospera/forecast" + (javaScript ? "" : "#next"));
        var withLoan = await WorthAsync();
        Assert.NotEqual(rough, withLoan);
        await page.GetByRole(AriaRole.Link, new() { Name = "Debts", Exact = true }).ClickAsync();
        var debts = page.Locator("section[aria-labelledby=debts-ahead]");
        await Assertions.Expect(debts).ToBeVisibleAsync();
        var owed = await debts.Locator(".money--debt").AllInnerTextsAsync();
        Assert.Equal("\u2212$300,000", owed[0]);
        Assert.True(string.CompareOrdinal(owed[1], owed[0]) < 0, $"Owed went from {owed[0]} to {owed[1]}.");

        // Then the pay.
        await AskedForAsync("?show=debts");
        await Assertions.Expect(next.Locator("h2").First).ToHaveTextAsync("Employer Pay");
        await next.GetByRole(AriaRole.Link, new() { Name = "Add pay details" }).ClickAsync();
        // In a panel over the forecast, not on the page of bills and income.
        var pay = next.Locator("#pay form").First;
        await pay.GetByLabel("Pay before tax, a year").FillAsync("104,000");
        await pay.GetByRole(AriaRole.Button, new() { Name = "Save pay details" }).ClickAsync();
        // Back to the graph it was opened over.
        await page.WaitForURLAsync(scene.Host.BaseUrl + "/prospera/forecast?show=debts" + (javaScript ? "" : "#next"));
        await Assertions.Expect(page.Locator("#over[open]")).ToHaveCountAsync(0);
        Assert.NotEqual(withLoan, await WorthAsync());
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?show=debts");
        await page.Locator("#tax a").ClickAsync();
        await Assertions.Expect(next.GetByText("Tax year 2026\u201327")).ToBeVisibleAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?show=debts");

        // The events behind a figure add up to it.
        var interest = debts.GetByRole(AriaRole.Link, new() { Name = "of interest" });
        var figure = (await interest.InnerTextAsync()).Split(' ')[0];
        await interest.ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Behind the forecast");
        var total = await page.Locator(".lead-says strong").InnerTextAsync();
        Assert.Equal(decimal.Parse(figure.TrimStart('$'), System.Globalization.CultureInfo.InvariantCulture),
            Math.Round(decimal.Parse(total.TrimStart('\u2212', '$'), System.Globalization.CultureInfo.InvariantCulture), MidpointRounding.AwayFromZero));

        async Task<string> WorthAsync()
        {
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?show=worth");
            await page.FiguresAsync();
            return await page.Locator(".safe-figure").First.InnerTextAsync();
        }

        async Task AskedForAsync(string graph = "")
        {
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast" + graph);
            await page.OpenPanelAsync("Make this more accurate", javaScript);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Each_person_shows_in_the_graphs(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SetUpAsync();
        var sam = await scene.Api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        await scene.Api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = "Joint savings", Kind = AccountKind.Savings, OpeningDate = Scene.Day(new(2026, 1, 1)), OpeningBalanceCents = 1_000_001, Source = BalanceSource.Transactions,
            Owners = { new AccountOwner { PersonId = scene.Alex.Id, BasisPoints = 7000 }, new AccountOwner { PersonId = sam.Id, BasisPoints = 3000 } },
        });
        var page = await scene.SignInAsync(javaScript, phone, phone ? ColorScheme.Dark : ColorScheme.Light);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast?years=1");
        var cash = page.Locator("section[aria-labelledby=cash-ahead]");
        await Assertions.Expect(cash.Locator(".legend .owner")).ToHaveCountAsync(0);

        await page.GetByRole(AriaRole.Button, new() { Name = "Show each person" }).ClickAsync();
        await page.WaitForURLAsync(scene.Host.BaseUrl + "/prospera/forecast?years=1&people=1");
        await Assertions.Expect(cash.Locator(".legend .owner")).ToHaveTextAsync(["Alex", "Sam"]);
        await page.GetByRole(AriaRole.Link, new() { Name = "5 years" }).ClickAsync();
        await page.WaitForURLAsync(scene.Host.BaseUrl + "/prospera/forecast?years=5&people=1");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Show each person", Pressed = true })).ToBeVisibleAsync();
        await Assertions.Expect(cash.Locator(".legend .owner")).ToHaveTextAsync(["Alex", "Sam"]);

        if (javaScript)
        {
            await page.EvaluateAsync(Checks.OpenEverything);
            Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
            Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooSmall));
            await page.EvaluateAsync(Checks.Shorten);
            Assert.Empty((await page.RunAxe(new AxeRunOptions { ResultTypes = [ResultType.Violations] })).Violations.Select(v => $"{v.Id}: {v.Nodes[0].Html}"));
        }
    }
}
