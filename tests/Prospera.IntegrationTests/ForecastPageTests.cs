using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>/prospera/forecast and /forecast/events. Each test has a database of its own, because a forecast is of everything in it.</summary>
public sealed partial class ForecastPageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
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
        pay = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Day job", Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = home.Alex.Id, AmountCents = 300_000,
            CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id, Frequency = Frequency.Fortnightly, FirstDue = Day(2027, 1, 8), MatchText = "PAY",
        });
    }

    private async Task EnterDetailsAsync()
    {
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2050, 6, 30),
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id,
            },
        });
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 10_400_000 });
    }

    private Task<RunForecastResponse> RunAsync(int years) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = years });

    private static string[] PanelsOf(string html) => [.. Regex.Matches(html, "<section class=\"(?:part|sheet)\".*?</section>", RegexOptions.Singleline).Select(m => m.Value)];

    /// <summary>Every graph, which the page shows one at a time, then the panels behind them.</summary>
    private async Task<string> AllOfItAsync(string query = "")
    {
        var html = "";
        foreach (var show in new[] { "", "balances", "worth", "debts" }) html += await browser.ReadPageAsync($"/prospera/forecast{query}{(query.Length == 0 ? "?" : "&")}show={show}");
        return html + await TaxAsync(query);
    }

    private Task<string> TaxAsync(string query = "") => browser.ReadPageAsync("/prospera/forecast/tax" + query);

    private Task<string> NextAsync() => browser.ReadPageAsync("/prospera/forecast/details");

    [Fact]
    public async Task Forecast_figures_match_the_api()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();
        var run = await RunAsync(1);

        var html = await AllOfItAsync("?years=1");

        Assert.Contains("Household net worth in December 2027", html);
        Assert.Contains($"{MoneyText.Dollars(run.Points[^1].NetWorthCents)}</span>", html);
        var debts = PanelsOf(html).Single(p => p.Contains("id=\"debts-ahead\""));
        Assert.Contains($"{MoneyText.Dollars(run.Points.Sum(p => p.InterestChargedCents))} of interest", debts);
        var cash = PanelsOf(html).Single(p => p.Contains("id=\"cash-ahead\""));
        foreach (var month in run.Points.Skip(2))
        {
            Assert.Contains($">{MoneyText.Dollars(month.MoneyInCents)}</a>", cash);
            Assert.Contains($">{MoneyText.Dollars(month.MoneyOutCents)}</a>", cash);
        }

        Assert.Contains($"at <strong class=\"num\">{MoneyText.Dollars(run.LowestCashCents)}</strong>", cash);
        Assert.Contains("The total across one account, of every day to", cash);
        Assert.Contains("Money out includes loan repayments.", cash);
        var tax = Assert.Single(run.TaxYears);
        Assert.Contains(MoneyText.Dollars(tax.PayableCents), await TaxAsync("?years=1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?years=30")]
    public async Task Each_graph_has_a_table(string query)
    {
        await ArrangeAsync();
        await EnterDetailsAsync();

        var charts = PanelsOf(await AllOfItAsync(query)).Where(p => p.Contains("<svg viewBox")).ToList();

        Assert.Equal(5, charts.Count);
        Assert.All(charts, c => Assert.Contains("Show these figures as a table", c));
    }

    [Fact]
    public async Task Estimate_wording_is_on_every_projected_panel()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();

        var panels = PanelsOf(await AllOfItAsync()).ToList();
        var events = PanelsOf(await browser.ReadPageAsync("/prospera/forecast/events"));

        foreach (var id in new[] { "ahead", "debts-ahead", "balances-ahead", "cash-ahead", "look-head" })
            Assert.All(panels.Where(p => p.Contains($"aria-labelledby=\"{id}\"")).DefaultIfEmpty(""), p => Assert.Contains("Not financial or tax advice.", p));
        Assert.Contains("Not financial or tax advice.", await TaxAsync());
        Assert.Contains("Not financial or tax advice.", events[^1]);
    }

    [Fact]
    public async Task Gaps_ask_for_the_missing_terms()
    {
        await ArrangeAsync();
        var run = await RunAsync(5);

        var html = await browser.ReadPageAsync("/prospera/forecast");

        Assert.Matches("(?s)id=\"next\".*?href=\"/prospera/forecast/details\".*?Make this more accurate.*?first: Home loan", html);
        var next = await NextAsync();
        Assert.All(run.Gaps, g => Assert.Contains(g.Message, next));
        // The loan is first, though the pay is asked for too.
        Assert.Matches("(?s)This one matters most.*?<h2>Home loan</h2>.*?btn--primary.*?Add its rate and term.*?Day job.*?Add pay details", next);
        var link = $"/prospera/accounts/{loan.Id}/terms?from=forecast";
        Assert.Contains($"href=\"{link}\"", next);
        Assert.Contains("No tax is worked out yet.", await TaxAsync());

        // It leads to the form, and saving goes back for the next.
        using var there = await browser.GetAsync($"/prospera/accounts/{loan.Id}?from=forecast", Ct); // where it used to lead
        Assert.Equal($"/prospera/accounts/{loan.Id}/terms?from=forecast", new Uri(new Uri("http://localhost"), there.Headers.Location!).PathAndQuery);
        using var saved = await browser.SendFormAsync($"/prospera/accounts/{loan.Id}/terms?from=forecast", $"/prospera/accounts/{loan.Id}/terms", ("rates", "6"), ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2050-06-30"),
            ("repayment_frequency", "Monthly"), ("first_repayment", "2027-01-01"), ("paid_from_account_id", everyday.Id));
        Assert.Equal("/prospera/forecast#next", saved.Headers.Location!.OriginalString);
        Assert.Matches("(?s)This one matters most.*?<h2>Day job</h2>", await NextAsync());
    }

    [Fact]
    public async Task What_a_rental_s_loan_lacks_is_asked_for_on_the_loan()
    {
        await ArrangeAsync();
        var unit = await home.AddAsync(AccountKind.Property);
        await home.RecordAsync(unit, Day(2026, 12, 1), 60_000_000);
        var rent = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Rent", Kind = RecurringKind.Income, AccountId = everyday.Id, AmountCents = 200_000, CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
            Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 10), MatchText = "RENT",
        });
        await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { ItemIds = { rent.Id }, LoanAccountId = loan.Id });
        Assert.Contains((await RunAsync(5)).Gaps, g => g.Kind == ForecastGapKind.RentalInterestLeftOut && g.AccountId == loan.Id);

        var next = await NextAsync();

        Assert.Matches($"(?s)Interest, Home loan.*?href=\"/prospera/accounts/{loan.Id}/terms\\?from=forecast\"[^>]*>See its details", next);
        // Each account's link opens what it says, without being sent on.
        var links = Regex.Matches(next, "href=\"(/prospera/accounts/[^\"]+)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
        Assert.NotEmpty(links);
        foreach (var link in links)
        {
            using var there = await browser.GetAsync(link, Ct);
            Assert.True(there.StatusCode == HttpStatusCode.OK, $"{link}: {there.StatusCode}");
        }
    }

    [Fact]
    public async Task Spending_nobody_sorted_is_asked_about_with_what_it_comes_to()
    {
        var joint = await home.AddAsync(home.NewJointAccount(opening: 9_000_000));
        await home.SpendAsync(joint, Day(2026, 12, 20), -395_200, "Hardware");
        var budget = (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        await home.PostAsync<Envelope>($"/prospera/v1/budgets/{budget.Id}/envelopes", new CreateEnvelopeRequest
        {
            Name = "Groceries", Kind = EnvelopeKind.Spending, WeeklyCents = 25_000, CategoryIds = { (await home.AddCategoryAsync()).Id },
        });

        var next = await NextAsync();

        // 3,952 over 13 weeks.
        Assert.Matches("(?s)This one matters most.*?<h2>Not sorted yet, Joint</h2>.*?\\$304 a week.*?it isn't in the forecast.*?btn--primary.*?Sort them", System.Net.WebUtility.HtmlDecode(next));
    }

    [Fact]
    public async Task Assumed_tax_year_is_labelled()
    {
        await ArrangeAsync();
        await EnterDetailsAsync();
        var warning = (await RunAsync(5)).Warnings.Single(w => w.Kind == ForecastWarningKind.AssumedTaxYear);

        var html = await browser.ReadPageAsync("/prospera/forecast?years=5");

        Assert.Contains(warning.Label, PanelsOf(html).Single(p => p.Contains("id=\"look-head\"")));
        var tax = await TaxAsync("?years=5");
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

        var html = await browser.ReadPageAsync("/prospera/forecast/events?years=1&figure=MoneyOut&from=2027-01-01&to=2027-01-31");

        Assert.Contains(MoneyText.Format(-january.MoneyOutCents, plus: true), html);
        Assert.Contains("transfer out", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pay, after tax", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/prospera/forecast?years=1\"", html);
        Assert.Contains("This is before the first date.", await browser.ReadPageAsync("/prospera/forecast/events?from=2027-02-01&to=2027-01-01"));
        Assert.Contains("Enter the dates as day, month and year.", await browser.ReadPageAsync("/prospera/forecast/events?from=soon"));
        Assert.Contains("Later events", await browser.ReadPageAsync("/prospera/forecast/events?years=30&from=2027-01-01&shown=100000"));

        // Without dates it is a row for each month, and one that is open has the same events.
        html = await browser.ReadPageAsync("/prospera/forecast/events?years=30");
        Assert.Equal(12, Regex.Count(html, "<li id=\"in-"));
        Assert.Contains("Show 12 more months", html);
        html = await browser.ReadPageAsync("/prospera/forecast/events?years=1&figure=MoneyOut&month=2027-01");
        Assert.Matches($"(?s)id=\"in-2027-01\".*?{Regex.Escape(MoneyText.Format(-january.MoneyOutCents, plus: true))}.*?class=\"rows month-events\"", html);
    }

    [Fact]
    public async Task One_person_sees_their_share_and_an_empty_household_what_to_do()
    {
        Assert.Contains("Nothing to look ahead from yet", await browser.ReadPageAsync("/prospera/forecast"));
        await ArrangeAsync();
        await home.AddAsync(home.NewJointAccount(opening: 1_000_000));

        var html = await browser.ReadPageAsync($"/prospera/forecast?years=10&who={home.Sam.Id}&show=worth");

        Assert.Contains($"{home.Sam.DisplayName}'s net worth in December 2036", html);
        Assert.DoesNotContain("Home loan", html);
        Assert.Matches("This is a rough start: (one detail|[0-9]+ details) would make it more accurate.", html);
        Assert.Matches("(?s)<nav class=\"subtabs\".*?href=\"/prospera/forecast\" aria-current=\"page\"", html);
        Assert.Matches("(?s)<nav class=\"subtabs\".*?href=\"/prospera/whatif\"", html);
    }

    /// <summary>
    /// Two people paid into one joint account, so that both their tax settles there on one day, with odd amounts, a loan, money
    /// moved once, and more into super than the cap allows from before the forecast begins.
    /// </summary>
    private async Task ArrangeTwoAsync()
    {
        everyday = await home.AddAsync(home.NewJointAccount(opening: 2_000_001));
        var request = home.NewJointAccount(AccountKind.Mortgage, -50_000_001);
        (request.Name, request.Source) = ("Home loan", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
        foreach (var (person, name, gross, extra) in new[] { (home.Alex, "Day job", 13_000_000L, 150_000L), (home.Sam, "Other job", 9_100_000L, 0L) })
        {
            var super = home.NewAccount(AccountKind.Super);
            (super.Name, super.Owners[0].PersonId) = ($"{name} super", person.Id);
            var fund = await home.AddAsync(super);
            await home.RecordAsync(fund, Day(2026, 12, 1), 5_000_001);
            pay = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = name, Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = person.Id, AmountCents = 300_000,
                CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id, Frequency = Frequency.Fortnightly, FirstDue = Day(2027, 1, 8), MatchText = name,
            });
            await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = gross, NetPerPayCents = 250_001, SacrificePerPayCents = extra, SuperAccountId = fund.Id });
        }

        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2050, 6, 30),
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id,
            },
        });
    }

    [GeneratedRegex("""<a [^>]*href="(?<href>/prospera/forecast/events[^"]*)"[^>]*>(?<text>[^<]*\$[^<]*)</a>""")] private static partial Regex Figures();
    [GeneratedRegex("""They add up to <strong class="money">(?<total>[^<]*)</strong>""")] private static partial Regex Totals();
    [GeneratedRegex(@"\$\d{1,3}(,\d{3})*(\.\d\d)?")] private static partial Regex Dollars();

    /// <summary>What the events at an address add up to, without its sign, in whole dollars.</summary>
    private async Task<string> AddedUpAsync(string href)
    {
        var html = WebUtility.HtmlDecode(await browser.ReadPageAsync(WebUtility.HtmlDecode(href)));
        if (html.Contains("No events", StringComparison.Ordinal)) return "$0";
        var total = Dollars().Match(Totals().Match(html).Groups["total"].Value).Value;
        return MoneyText.Dollars((long)(decimal.Parse(total[1..], NumberStyles.Number, CultureInfo.InvariantCulture) * 100));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Alex")]
    [InlineData("Sam")]
    [InlineData("each")]
    public async Task Every_figure_leads_to_events_that_add_up_to_it(string who)
    {
        await ArrangeTwoAsync();
        var person = who.Length == 0 ? "" : who == "each" ? "&people=1" : $"&who={(who == "Alex" ? home.Alex : home.Sam).Id}";
        var html = await AllOfItAsync($"?years=1{person}");
        // Settled in the second year of a longer run too.
        html += await TaxAsync($"?years=5{person}");

        var links = Figures().Matches(html).Select(m => (Href: m.Groups["href"].Value, Text: WebUtility.HtmlDecode(m.Groups["text"].Value))).Distinct().ToList();

        var wrong = new List<string>();
        foreach (var (href, text) in links)
        {
            var added = await AddedUpAsync(href);
            if (added != Dollars().Match(text).Value) wrong.Add($"{text} leads to {added}: {href}");
        }

        Assert.Empty(wrong);
        Assert.Contains(links, l => l.Text.Contains("Refund of") || l.Text.StartsWith("Pay ", StringComparison.Ordinal));
        Assert.True(links.Count > 24);
    }

    [Fact]
    public async Task Each_person_is_shown_when_asked_for_and_that_is_remembered()
    {
        await ArrangeTwoAsync();
        var key = $"<title>[^<]*Money in [^<]*{Regex.Escape(home.Alex.DisplayName)} \\$";
        var html = await browser.ReadPageAsync("/prospera/forecast?years=1");
        Assert.DoesNotMatch(key, html);
        Assert.Contains("aria-pressed=\"false\">Show each person", html);
        Assert.DoesNotContain("s-p1", html);

        var on = await browser.SendFormAsync("/prospera/forecast?years=1", "/prospera/forecast/people", ("people", "1"));
        Assert.Equal("/prospera/forecast?years=1&people=1", on.Headers.Location!.OriginalString);
        html = WebUtility.HtmlDecode(await browser.ReadPageAsync("/prospera/forecast?years=1&people=1"));
        Assert.Matches(key, html);
        Assert.Matches("aria-pressed=\"true\">.*Show each person", html);
        Assert.Contains("href=\"/prospera/forecast?years=5&people=1\"", html);
        Assert.Contains("href=\"/prospera/export/forecast?years=1&people=1\"", html);
        // Money at hand has a likely range, which is only known for all of it, so it is one line whoever is shown.
        foreach (var panel in PanelsOf(WebUtility.HtmlDecode(await AllOfItAsync("?years=1&people=1"))).Where(p => (p.Contains("<svg viewBox=\"0 0 900") || p.Contains("class=\"multiples\"")) && !p.Contains("id=\"at-hand\"")))
            Assert.All(new[] { home.Alex, home.Sam }, p => Assert.Matches($"<th scope=\"col\" class=\"r\">{Regex.Escape(p.DisplayName)}", panel));

        // This browser remembers it, and an address that says otherwise wins.
        Assert.Matches(key, WebUtility.HtmlDecode(await browser.ReadPageAsync("/prospera/forecast")));
        Assert.DoesNotMatch(key, WebUtility.HtmlDecode(await browser.ReadPageAsync("/prospera/forecast?people=0")));

        // One person's graphs are in their colour, and need no such choice.
        html = WebUtility.HtmlDecode(await browser.ReadPageAsync($"/prospera/forecast?people=1&who={home.Sam.Id}"));
        Assert.Contains("class=\"whose of-p2\"", html);
        Assert.DoesNotContain("Show each person", html);
        Assert.Contains("href=\"/prospera/forecast?people=1\"", html);

        var off = await browser.SendFormAsync("/prospera/forecast?years=1&people=1", "/prospera/forecast/people", ("people", "0"));
        Assert.Equal("/prospera/forecast?years=1&people=0", off.Headers.Location!.OriginalString);
        Assert.DoesNotMatch(key, WebUtility.HtmlDecode(await browser.ReadPageAsync("/prospera/forecast")));
    }

    [Fact]
    public async Task What_goes_over_the_cap_is_shown_when_the_events_are_all_of_it()
    {
        await ArrangeTwoAsync();
        var warnings = (await RunAsync(5)).Warnings.Where(w => w.Kind == ForecastWarningKind.ConcessionalCapPassed).ToList();
        Assert.True(warnings.Count >= 5);

        var look = PanelsOf(await browser.ReadPageAsync("/prospera/forecast?years=5")).Single(p => p.Contains("id=\"look-head\""));

        // The first year began before the forecast, so its events aren't all of what went in.
        var links = Regex.Matches(look, "<a[^>]*href=\"(/prospera/forecast/events[^\"]*)\"[^>]*>(?:[^<]*<span class=\"visually-hidden\">: )?See what goes in(?:</span>)?</a>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(warnings.Count - 1, links.Count);
        foreach (var (warning, href) in warnings.Skip(1).Zip(links)) Assert.Equal(MoneyText.Dollars(warning.Cents), await AddedUpAsync(href));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lowest_cash_is_the_lowest_day_with_its_date(bool alex)
    {
        everyday = await home.AddAsync(home.NewJointAccount(opening: 1_000_001));
        async Task ItemAsync(RecurringKind kind, long cents, string name, int day) => await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = kind, AccountId = everyday.Id, AmountCents = cents, CategoryId = (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
            Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, day), MatchText = name,
        });
        await ItemAsync(RecurringKind.Bill, -300_000, "Rent", 5);
        await ItemAsync(RecurringKind.Income, 310_000, "Board", 20);

        var html = await browser.ReadPageAsync($"/prospera/forecast?years=1{(alex ? $"&who={home.Alex.Id}" : "")}");

        // $10,000.01 less $3,000 on 5 January. Every later month begins $100 better off.
        var cash = Regex.Replace(PanelsOf(html).Single(p => p.Contains("id=\"cash-ahead\"")), "<[^>]*>|\\s+", " ");
        Assert.Matches($@"Your cash is lowest on 5 Jan 2027, at +\${(alex ? "3,500" : "7,000")} +\.", cash);
    }
}
