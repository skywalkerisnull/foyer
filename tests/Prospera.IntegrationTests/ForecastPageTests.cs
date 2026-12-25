using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>/forecast and /forecast/events. Each test has a database of its own, because a forecast is of everything in it.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class ForecastPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 25));
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!;
    private Account loan = null!;
    private RecurringItem pay = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    /// <summary>An everyday account, a home loan and a pay, with nothing entered for the forecast.</summary>
    private async Task ArrangeAsync()
    {
        everyday = await home.AddAsync(opening: 2_000_000);
        var request = home.NewAccount(AccountKind.Mortgage, -50_000_000);
        (request.Name, request.Source) = ("Home loan", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
        pay = await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Day job", Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = home.Alex.Id, AmountCents = 300_000,
            CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id, Frequency = Frequency.Fortnightly, FirstDue = Day(2027, 1, 8), MatchText = "PAY",
        });
    }

    private async Task EnterDetailsAsync()
    {
        await home.PutAsync<AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2050, 6, 30),
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id,
            },
        });
        await home.PutAsync<PayDetail>($"/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 10_400_000 });
    }

    private Task<RunForecastResponse> RunAsync(int years) => home.PostAsync<RunForecastResponse>("/v1/forecast:run", new RunForecastRequest { Years = years });

    private static string[] PanelsOf(string html) => [.. Regex.Matches(html, "<section class=\"panel\".*?</section>", RegexOptions.Singleline).Select(m => m.Value)];

    [Fact]
    public async Task Forecast_figures_match_the_api()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();
        var run = await RunAsync(1);

        var html = await browser.ReadPageAsync("/forecast?years=1");

        Assert.Contains("Household net worth in December 2027", html);
        Assert.Contains($"<span class=\"safe-figure\">{MoneyText.Dollars(run.Points[^1].NetWorthCents)}</span>", html);
        var debts = PanelsOf(html).Single(p => p.Contains("id=\"debts-ahead\""));
        Assert.Contains($"{MoneyText.Dollars(run.Points.Sum(p => p.InterestChargedCents))} of interest", debts);
        var cash = PanelsOf(html).Single(p => p.Contains("id=\"cash-ahead\""));
        foreach (var month in run.Points.Skip(2))
        {
            Assert.Contains($">{MoneyText.Dollars(month.MoneyInCents)}</a>", cash);
            Assert.Contains($">{MoneyText.Dollars(month.MoneyOutCents)}</a>", cash);
        }

        Assert.Contains($">{MoneyText.Dollars(run.Points.Min(p => p.BalancesCents[run.Accounts.Select(a => a.Id).ToList().IndexOf(everyday.Id)]))}</a>", cash);
        Assert.Contains("Lowest cash, total across one account:", cash);
        Assert.Contains("Money out includes loan repayments.", cash);
        var tax = Assert.Single(run.TaxYears);
        Assert.Contains(MoneyText.Dollars(tax.PayableCents), PanelsOf(html).Single(p => p.Contains("id=\"tax-ahead\"")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?years=30")]
    public async Task Each_graph_has_a_table(string query)
    {
        await ArrangeAsync();
        await EnterDetailsAsync();

        var charts = PanelsOf(await browser.ReadPageAsync("/forecast" + query)).Where(p => p.Contains("<svg viewBox")).ToList();

        Assert.Equal(4, charts.Count);
        Assert.All(charts, c => Assert.Contains("Show these figures as a table", c));
    }

    [Fact]
    public async Task Estimate_wording_is_on_every_projected_panel()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();

        var panels = PanelsOf(await browser.ReadPageAsync("/forecast")).ToList();
        var events = PanelsOf(await browser.ReadPageAsync("/forecast/events"));

        foreach (var id in new[] { "ahead", "debts-ahead", "balances-ahead", "cash-ahead", "look-head", "tax-ahead" })
            Assert.Contains("Not financial or tax advice.", panels.Single(p => p.Contains($"<h2 id=\"{id}\"") || p.Contains($"id=\"{id}\">Household")));
        Assert.Contains("Not financial or tax advice.", events[^1]);
    }

    [Fact]
    public async Task Gaps_ask_for_the_missing_terms()
    {
        await ArrangeAsync();
        var run = await RunAsync(5);

        var html = await browser.ReadPageAsync("/forecast");

        var next = PanelsOf(html).Single(p => p.Contains("id=\"next-head\""));
        Assert.All(run.Gaps, g => Assert.Contains(g.Message, next));
        // The loan is first, though the pay is asked for too.
        Assert.Matches("(?s)This one matters most.*?<h3>Home loan</h3>.*?btn--primary.*?Add its rate and term.*?Day job.*?Add pay details", next);
        var link = $"/accounts/{loan.Id}?from=forecast";
        Assert.Contains($"href=\"{link}#forecast\"", next);
        Assert.Contains("No tax is worked out yet.", html);

        // Its form is open there, and saving goes back for the next.
        Assert.Matches("(?s)id=\"forecast\".*?<details class=\"reveal\" open", await browser.ReadPageAsync(link));
        using var saved = await browser.SendFormAsync(link, $"/accounts/{loan.Id}/terms", ("rates", "6"), ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2050-06-30"),
            ("repayment_frequency", "Monthly"), ("first_repayment", "2027-01-01"), ("paid_from_account_id", everyday.Id));
        Assert.Equal("/forecast#next", saved.Headers.Location!.OriginalString);
        Assert.Matches("(?s)This one matters most.*?<h3>Day job</h3>", await browser.ReadPageAsync("/forecast"));
    }

    [Fact]
    public async Task Assumed_tax_year_is_labelled()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();
        var warning = (await RunAsync(5)).Warnings.Single(w => w.Kind == ForecastWarningKind.AssumedTaxYear);

        var html = await browser.ReadPageAsync("/forecast?years=5");

        Assert.Contains(warning.Label, PanelsOf(html).Single(p => p.Contains("id=\"look-head\"")));
        var tax = PanelsOf(html).Single(p => p.Contains("id=\"tax-ahead\""));
        Assert.Contains("Tax year 2028\u201329, assumed rates", tax);
        Assert.Contains("later years probably overstate tax", tax);
        Assert.Matches("(?s)Not confirmed.*?\\$32,500.*?\\$270,830", tax);
    }

    [Fact]
    public async Task Events_add_up_to_the_figure_that_led_there()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();
        var january = (await RunAsync(1)).Points.Single(p => p.Date.Equals(Day(2027, 1, 31)));

        var html = await browser.ReadPageAsync("/forecast/events?years=1&figure=MoneyOut&from=2027-01-01&to=2027-01-31");

        Assert.Contains(MoneyText.Format(-january.MoneyOutCents, plus: true), html);
        Assert.Contains("Transfer out", html);
        Assert.DoesNotContain("Pay, after tax</td>", html);
        Assert.Contains("href=\"/forecast?years=1\"", html);
        Assert.Contains("This is before the first date.", await browser.ReadPageAsync("/forecast/events?from=2027-02-01&to=2027-01-01"));
        Assert.Contains("Enter the dates as day, month and year.", await browser.ReadPageAsync("/forecast/events?from=soon"));
        Assert.Contains("Later events", await browser.ReadPageAsync("/forecast/events?years=30"));
    }

    [Fact]
    public async Task One_person_sees_their_share_and_an_empty_household_what_to_do()
    {
        Assert.Contains("Nothing to look ahead from yet", await browser.ReadPageAsync("/forecast"));
        await ArrangeAsync();
        await home.AddAsync(home.NewJointAccount(opening: 1_000_000));

        var html = await browser.ReadPageAsync($"/forecast?years=10&who={home.Sam.Id}");

        Assert.Contains($"{home.Sam.DisplayName}'s net worth in December 2036", html);
        Assert.DoesNotContain("Home loan", html);
        Assert.Matches("(?s)Looking ahead.*?href=\"/forecast\" aria-current=\"page\"", html);
        Assert.Matches("(?s)Looking ahead.*?href=\"/whatif\"", html);
    }
}
