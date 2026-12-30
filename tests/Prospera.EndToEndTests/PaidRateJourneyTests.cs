using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>What a savings account has paid, on a phone: from its interest to the forecast's rate and back, and a rate that no longer fits.</summary>
public sealed class PaidRateJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task What_it_has_paid_is_used_with_one_tap_and_undone()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var savings = await scene.AddAccountAsync("Rainy day", AccountKind.Savings, 2_000_000);
        await PayAsync(scene, savings, 475, 475, 475, 475, 475, 475);

        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{savings.Id}");
        var (part, forecast) = (page.Locator("#paid-rate"), page.Locator("#forecast"));

        await Assertions.Expect(part).ToContainTextAsync("Has paid about 4.75% a year since July 2026.");
        await Assertions.Expect(part).ToContainTextAsync("The forecast has no rate for this account yet.");
        await part.GetByText("Which months go by it").ClickAsync();
        await Assertions.Expect(part.GetByRole(AriaRole.Row)).ToHaveCountAsync(6);
        await NothingSidewaysAsync(page);

        await part.GetByRole(AriaRole.Button, new() { Name = "Use it for the forecast" }).ClickAsync();
        await Assertions.Expect(part).ToContainTextAsync("The forecast goes by this now.");
        await Assertions.Expect(forecast).ToContainTextAsync("4.75% a year");
        await NothingSidewaysAsync(page);

        await part.GetByRole(AriaRole.Button, new() { Name = "Undo using what it paid" }).ClickAsync();
        await Assertions.Expect(part).ToContainTextAsync("The forecast's rate is as it was.");
        await Assertions.Expect(forecast).ToContainTextAsync("Add its interest rate");
        // It was answered, but can still be used.
        await Assertions.Expect(part.GetByRole(AriaRole.Button, new() { Name = "Use it for the forecast" })).ToBeVisibleAsync();
        await Assertions.Expect(part.GetByRole(AriaRole.Button, new() { Name = "Don't offer this" })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_rate_that_no_longer_fits_is_in_needs_a_look_until_somebody_keeps_it()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var savings = await scene.AddAccountAsync("Rainy day", AccountKind.Savings, 2_000_000);
        await PayAsync(scene, savings, 500, 500, 500, 475, 475, 475);
        await scene.Api.CallAsync<AccountTerms>(HttpMethod.Put, $"/prospera/v1/accounts/{savings.Id}/terms", new SetAccountTermsRequest { Savings = new() { Rates = { new RateStep { From = Scene.Day(new(2026, 1, 1)), RateBp = 500 } } } });

        var page = await scene.SignInAsync();
        await page.GotoAsync($"{scene.Host.BaseUrl}/attention");
        var said = page.GetByText("Rainy day: the rate you entered no longer fits its interest");
        await Assertions.Expect(said).ToBeVisibleAsync();

        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{savings.Id}");
        var part = page.Locator("#paid-rate");
        await Assertions.Expect(part).ToContainTextAsync("Has paid about 4.75% a year since September 2026.");
        await Assertions.Expect(part).ToContainTextAsync("The forecast goes by 5%.");
        await part.GetByRole(AriaRole.Button, new() { Name = "Keep mine" }).ClickAsync();
        await Assertions.Expect(part).ToContainTextAsync("You won't be told again unless it pays another rate.");
        await Assertions.Expect(page.Locator("#forecast")).ToContainTextAsync("5% a year");

        await page.GotoAsync($"{scene.Host.BaseUrl}/attention");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        await Assertions.Expect(said).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task One_linked_to_a_loan_says_so_and_one_whose_loan_is_elsewhere_can_be_told()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var (linked, elsewhere) = (await scene.AddAccountAsync("Rainy day", AccountKind.Savings, 2_000_000), await scene.AddAccountAsync("Holidays", AccountKind.Savings, 2_000_000));
        await scene.EnterLoanAsync(new() { RepaymentType = RepaymentType.PrincipalAndInterest, OffsetPeriods = new() { Periods = { new OffsetPeriod { AccountId = linked.Id } } } });

        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{linked.Id}");
        var (part, forecast) = (page.Locator("#paid-rate"), page.Locator("#forecast"));
        await Assertions.Expect(part).ToContainTextAsync($"Pays no interest: it takes it off {scene.Loan.Name} instead.");
        await Assertions.Expect(forecast).ToHaveCountAsync(0);
        await NothingSidewaysAsync(page);

        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{elsewhere.Id}");
        await Assertions.Expect(forecast).ToContainTextAsync("Add its interest rate");
        await forecast.GetByRole(AriaRole.Button, new() { Name = "It's paid no interest" }).ClickAsync();
        await Assertions.Expect(part).ToContainTextAsync("No interest.");
        await Assertions.Expect(forecast).ToHaveCountAsync(0);

        await part.GetByRole(AriaRole.Button, new() { Name = "It's paid interest" }).ClickAsync();
        await Assertions.Expect(forecast).ToContainTextAsync("Add its interest rate");
        await Assertions.Expect(part).ToHaveCountAsync(0);
    }

    /// <summary>Interest on each 1st up to December, each for the month before at its own rate, on $20,000 and what was paid before, and a finished statement of the last.</summary>
    internal static Task PayAsync(Scene scene, Account account, params int[] rates) => PayAsync(scene, account, proven: true, rates);

    internal static async Task PayAsync(Scene scene, Account account, bool proven, int[] rates)
    {
        var balance = 2_000_000L;
        foreach (var (i, bp) in rates.Index())
        {
            var on = new DateOnly(2026, 12, 1).AddMonths(i + 1 - rates.Length);
            var cents = (long)decimal.Round((decimal)balance * bp * on.AddDays(-1).Day / 3_650_000, MidpointRounding.AwayFromZero);
            await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Scene.Day(on), AmountCents = cents, Description = "Interest paid" });
            balance += cents;
        }

        if (!proven) return;
        var address = $"/prospera/v1/accounts/{account.Id}/reconciliation";
        var open = await scene.Api.CallAsync<Reconciliation>(HttpMethod.Post, address, new StartReconciliationRequest { StatementDate = Scene.Day(new(2026, 12, 1)), ClosingCents = balance });
        var lines = (await scene.Api.CallAsync<AccountReconciliation>(HttpMethod.Get, address)).Lines.Select(l => l.TransactionId);
        await scene.Api.CallAsync<TickTransactionsResponse>(HttpMethod.Post, $"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { lines } });
        var version = (await scene.Api.CallAsync<AccountReconciliation>(HttpMethod.Get, address)).Open.Version;
        await scene.Api.CallAsync<FinishReconciliationResponse>(HttpMethod.Post, $"/prospera/v1/reconciliations/{open.Id}:finish", new FinishReconciliationRequest { Version = version });
    }

    private static async Task NothingSidewaysAsync(IPage page)
    {
        await page.FiguresAsync();
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
    }
}
