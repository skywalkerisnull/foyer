using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>The forms that tell the forecast what it needs: account terms, assumptions and deductions. Each test has a database of its own.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class ForecastDetailPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private const string Assumptions = "/prospera/forecast/assumptions";
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 25));
    private Household home = null!;
    private HttpClient browser = null!;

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

    private Task<Account> LoanAsync()
    {
        var request = home.NewAccount(AccountKind.Mortgage, -50000000);
        request.Source = BalanceSource.Transactions;
        return home.AddAsync(request);
    }

    /// <summary>What it asks to be added opens as a panel over the forecast, at the panel's own address and not at one that leads to it.</summary>
    [Fact]
    public async Task What_is_missing_is_added_in_a_panel()
    {
        var everyday = await home.AddAsync(opening: 1_000_000);
        var loan = await LoanAsync();
        await home.SpendAsync(everyday, Day(2026, 9, 28), 1_300_000, "Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 20), -1_300, "Corner store");
        var paid = await home.SpendAsync(everyday, Day(2026, 10, 5), -260_000, "Loan");
        var received = await home.SpendAsync(loan, Day(2026, 10, 5), 260_000, "Repayment");
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

        var html = await browser.ReadPageAsync("/prospera/forecast/details");

        foreach (var kind in new[] { "income", "transfer" }) Assert.Matches($"<a href=\"/prospera/recurring/add\\?kind={kind}\"[^>]* data-panel", html);
        Assert.DoesNotContain("/prospera/recurring?", html);
    }

    private Task<AccountTerms> TermsAsync(Account account) => home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms");

    private static (string Page, string Action) FormOf(Account account) => ($"/prospera/accounts/{account.Id}", $"/prospera/accounts/{account.Id}/terms");

    private static (string, string)[] LoanFields(Account paidFrom, params (string Name, string Value)[] changes) =>
        [.. new Dictionary<string, string>
        {
            ["rates"] = "5.84%", ["repayment_type"] = "PrincipalAndInterest", ["term_ends"] = "2050-06-30", ["repayment_frequency"] = "Monthly",
            ["first_repayment"] = "2027-01-01", ["paid_from_account_id"] = paidFrom.Id, ["later_rate_0"] = "", ["later_from_0"] = "",
        }.Where(d => changes.All(c => c.Name != d.Key)).Select(d => (d.Key, d.Value)).Concat(changes)];

    [Fact]
    public async Task Loan_terms_are_entered_as_people_know_them()
    {
        var (loan, everyday, offset) = (await LoanAsync(), await home.AddAsync(), await home.AddAsync(AccountKind.Offset));
        var (page, action) = FormOf(loan);
        Assert.Contains("Add the rate and term", await (await browser.GetAsync(page, Ct)).Content.ReadAsStringAsync(Ct));

        using var refused = await browser.SendFormAsync(page, action, LoanFields(everyday, ("rates", "lots"), ("set_repayment_cents", "3300")));
        var html = await refused.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Enter a percentage with up to two decimals, such as 5.84.", html);
        Assert.Contains("value=\"lots\"", html);
        using var missing = await browser.SendFormAsync(page, action, LoanFields(everyday, ("term_ends", ""), ("paid_from_account_id", "")));
        html = await missing.ReadHtmlAsync();
        Assert.Contains("Enter the date the loan must be cleared by.", html);
        Assert.Contains("Choose an open transaction, savings or offset account.", html);

        using var saved = await browser.SendFormAsync(page, action, LoanFields(everyday,
            ("set_repayment_cents", "3,300"), ("offset_account_ids", offset.Id), ("later_rate_0", "6.1"), ("later_from_0", "2027-03-01"), ("interest_only_until", "2028-01-01")));

        Assert.Equal($"{page}#forecast", saved.Headers.Location!.OriginalString);
        var terms = (await TermsAsync(loan)).Loan;
        Assert.Equal([(584, Day(2026, 12, 25)), (610, Day(2027, 3, 1))], terms.Rates.Select(r => (r.RateBp, r.From)));
        Assert.Equal((RepaymentType.PrincipalAndInterest, null, 330000L, Frequency.Monthly, 1), (terms.RepaymentType, terms.InterestOnlyUntil, terms.SetRepaymentCents, terms.RepaymentFrequency, terms.ChargeDay));
        Assert.Equal([offset.Id], terms.OffsetAccountIds);
        html = await browser.ReadPageAsync(page);
        foreach (var words in new[] { "5.84% a year", "From 1 Mar 2027", "6.1% a year", "$3,300.00, monthly" }) Assert.Contains(words, html);
        Assert.Contains("changed the forecast terms of Test account", await browser.ReadPageAsync("/prospera/changes"));
    }

    [Fact]
    public async Task A_stale_form_is_refused_and_earlier_rates_are_kept()
    {
        var (loan, everyday) = (await LoanAsync(), await home.AddAsync());
        var (page, action) = FormOf(loan);
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 550 }, new RateStep { From = Day(2026, 6, 1), RateBp = 575 }, new RateStep { From = Day(2027, 6, 1), RateBp = 600 } },
                RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2050, 6, 30), RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id,
            },
        });
        var old = await browser.ReadPageAsync(action);
        Assert.Contains("value=\"5.75\"", old);

        // The later rate is cleared, which removes it.
        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, LoanFields(everyday, ("rates", "5.8"))), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, LoanFields(everyday)), Ct);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal([(550, Day(2026, 1, 1)), (580, Day(2026, 6, 1))], (await TermsAsync(loan)).Loan.Rates.Select(r => (r.RateBp, r.From)));

        using var removed = await browser.SendFormAsync(page, action + "/remove");
        Assert.Equal(AccountTerms.TermsOneofCase.None, (await TermsAsync(loan)).TermsCase);
        using var again = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, LoanFields(everyday)), Ct);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Regular_repayments_fill_in_a_loans_form()
    {
        var (loan, everyday) = (await LoanAsync(), await home.AddAsync());
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Repayment", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = loan.Id, AmountCents = -150000,
            Frequency = Frequency.Fortnightly, FirstDue = Day(2027, 1, 8), MatchText = "HOME LOAN",
        });

        var html = await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/terms");

        Assert.Contains("filled in from your transactions", html);
        foreach (var value in new[] { "1,500.00", "2027-01-08" }) Assert.Contains($"value=\"{value}\"", html);
        foreach (var chosen in new[] { everyday.Id, "Fortnightly" }) Assert.Contains($"value=\"{chosen}\" selected", html);
    }

    [Fact]
    public async Task Savings_cards_and_things_of_value_have_their_own_fields()
    {
        var (everyday, savings, card, shares, car) = (await home.AddAsync(), await home.AddAsync(AccountKind.Savings), await home.AddAsync(AccountKind.CreditCard), await home.AddAsync(AccountKind.Shares), await home.AddAsync(AccountKind.Vehicle));
        async Task<AccountTerms> SaveAsync(Account account, params (string, string)[] fields)
        {
            var (page, action) = FormOf(account);
            using var saved = await browser.SendFormAsync(page, action, fields);
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            return await TermsAsync(account);
        }

        using var noRule = await browser.SendFormAsync(FormOf(savings).Page, FormOf(savings).Action, ("rates", "4.5"), ("bonus_bp", "0.75"), ("bonus_rule", ""));
        Assert.Contains("Choose when the bonus is paid.", await noRule.ReadHtmlAsync());
        var saver = (await SaveAsync(savings, ("rates", "4.5"), ("bonus_bp", "0.75"), ("bonus_rule", "WhenBalanceGrew"))).Savings;
        Assert.Equal((450, 75, BonusRule.WhenBalanceGrew), (saver.Rates[0].RateBp, saver.BonusBp, saver.BonusRule));

        using var noAmount = await browser.SendFormAsync(FormOf(card).Page, FormOf(card).Action, ("paid_in_full", "false"), ("rate_bp", "20.99"), ("statement_day", "40"), ("due_day", "5"));
        Assert.Contains("Enter an amount.", await noAmount.ReadHtmlAsync());
        var full = (await SaveAsync(card, ("paid_in_full", "true"), ("rate_bp", ""), ("statement_day", "18"), ("due_day", "12"), ("paid_from_account_id", everyday.Id))).Card;
        Assert.Equal((true, 0, 18, 12, everyday.Id), (full.PaidInFull, full.RateBp, full.StatementDay, full.DueDay, full.PaidFromAccountId));

        var growth = (await SaveAsync(shares, ("yearly_rate_bp", "7"), ("income_yield_bp", "3.5"), ("income_paid_to_account_id", ""))).Growth;
        Assert.Equal((700, 350, ""), (growth.YearlyRateBp, growth.IncomeYieldBp, growth.IncomePaidToAccountId));
        Assert.Contains("Reinvested", await browser.ReadPageAsync($"/prospera/accounts/{shares.Id}"));
        Assert.Contains("The forecast changes its value by \u221215% a year", await browser.ReadPageAsync($"/prospera/accounts/{car.Id}"));
        Assert.Equal(-2000, (await SaveAsync(car, ("yearly_rate_bp", "-20"))).Growth.YearlyRateBp);
        Assert.DoesNotContain("For the forecast", await browser.ReadPageAsync($"/prospera/accounts/{everyday.Id}"));
    }

    [Fact]
    public async Task Pay_details_come_from_a_payslip()
    {
        var (everyday, super) = (await home.AddAsync(), await home.AddAsync(AccountKind.Super));
        var pay = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Pay", Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = home.Alex.Id, AmountCents = 300000, CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
            Frequency = Frequency.Fortnightly, FirstDue = Day(2027, 1, 8), MatchText = "PAY",
        });
        var (page, action) = ($"/prospera/recurring/{pay.Id}", $"/prospera/recurring/{pay.Id}/pay");
        var old = await browser.ReadPageAsync(page);
        Assert.Contains("value=\"3,000.00\"", old);
        Assert.Contains($"value=\"{super.Id}\" selected", old);

        using var wrong = await browser.SendFormAsync(page, action, ("gross_yearly_cents", ""), ("net_per_pay_cents", "3,000"));
        Assert.Contains("Enter an amount.", await wrong.ReadHtmlAsync());
        using var tooMuch = await browser.SendFormAsync(page, action, ("gross_yearly_cents", "60,000"), ("net_per_pay_cents", "3,000"));
        Assert.Contains("This is more than each pay before tax, less what goes into super.", await tooMuch.ReadHtmlAsync());
        (string, string)[] typed = [("gross_yearly_cents", "104,000"), ("net_per_pay_cents", "3,000"), ("sacrifice_per_pay_cents", "100"), ("super_account_id", super.Id)];
        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, typed), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, typed), Ct);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var now = await home.GetAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay");
        Assert.Equal((10400000L, 300000L, 10000L, super.Id), (now.GrossYearlyCents, now.NetPerPayCents, now.SacrificePerPayCents, now.SuperAccountId));
        Assert.Contains("$104,000.00", await browser.ReadPageAsync(page));
        using var removed = await browser.SendFormAsync(page, action + "/remove");
        Assert.Contains("Add pay details", await browser.ReadPageAsync(page));
    }

    [Fact]
    public async Task What_is_wrong_with_a_later_rate_shows_beside_it()
    {
        var (loan, everyday) = (await LoanAsync(), await home.AddAsync());
        var (page, action) = FormOf(loan);

        using var saved = await browser.SendFormAsync(page, action, LoanFields(everyday, ("later_rate_0", "6"), ("later_from_0", "2027-02-01")));

        // Beside the second later rate, though the first pair is cleared: the API is sent only two rates.
        using var high = await browser.SendFormAsync(page, action, LoanFields(everyday, ("later_rate_1", "60"), ("later_from_1", "2027-03-01")));
        var html = await high.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, high.StatusCode);
        Assert.Contains("Enter a rate from 0% to 50%.", ErrorOf(html, "later_rate_1"));
        Assert.Empty(ErrorOf(html, "rates"));

        // A change on the day the rate now began is a second rate for that day.
        using var twice = await browser.SendFormAsync(page, action, LoanFields(everyday, ("later_rate_0", "6"), ("later_from_0", "2026-12-25")));
        html = await twice.ReadHtmlAsync();
        Assert.Contains("Enter one rate for each date.", ErrorOf(html, "later_from_0"));
        Assert.Empty(ErrorOf(html, "rates"));
        using var now = await browser.SendFormAsync(page, action, LoanFields(everyday, ("rates", "60")));
        Assert.Contains("Enter a rate from 0% to 50%.", ErrorOf(await now.ReadHtmlAsync(), "rates"));

        // The error beside a field, or nothing.
        static string ErrorOf(string html, string name) => Regex.Match(html, $"<p class=\"field-error\" id=\"[^\"]*{name}-err\">(.*?)</p>", RegexOptions.Singleline).Groups[1].Value;
    }

    [Fact]
    public async Task Details_someone_has_changed_since_are_not_removed()
    {
        var (everyday, unit) = (await home.AddAsync(), await home.AddAsync(AccountKind.Property));
        var pay = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Pay", Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = home.Alex.Id, AmountCents = 300000, CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
            Frequency = Frequency.Fortnightly, FirstDue = Day(2027, 1, 8), MatchText = "PAY",
        });
        var entered = await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 10_400_000 });
        var rental = await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { CapitalWorksYearlyCents = 1 });
        var (payPage, unitPage) = (await browser.ReadPageAsync($"/prospera/recurring/{pay.Id}"), await browser.ReadPageAsync($"/prospera/accounts/{unit.Id}/rental/remove"));
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { Version = entered.Version, GrossYearlyCents = 11_000_000 });
        await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { Version = rental.Version, CapitalWorksYearlyCents = 2 });

        using var stalePay = await browser.SendAsync(Pages.FormRequest(payPage, $"/prospera/recurring/{pay.Id}/pay/remove"), Ct);
        using var staleRental = await browser.SendAsync(Pages.FormRequest(unitPage, $"/prospera/accounts/{unit.Id}/rental/remove"), Ct);

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (stalePay.StatusCode, staleRental.StatusCode));
        Assert.Equal(11_000_000, (await home.GetAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay")).GrossYearlyCents);
        Assert.Equal(2, (await home.GetAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental")).CapitalWorksYearlyCents);
    }

    [Fact]
    public async Task A_rental_has_its_loan_rent_and_costs()
    {
        var (everyday, unit, loan) = (await home.AddAsync(), await home.AddAsync(AccountKind.Property), await LoanAsync());
        var rent = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Unit rent", Kind = RecurringKind.Income, AccountId = everyday.Id, AmountCents = 200000, CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
            Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 8), MatchText = "RENT",
        });
        var (page, action) = ($"/prospera/accounts/{unit.Id}", $"/prospera/accounts/{unit.Id}/rental");
        var old = await browser.ReadPageAsync(action);

        using var wrong = await browser.SendFormAsync(page, action, ("capital_works_yearly_cents", "some"), ("item_ids", rent.Id));
        var html = await wrong.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Matches($"value=\"{rent.Id}\" checked", html);
        (string, string)[] typed = [("loan_account_id", loan.Id), ("capital_works_yearly_cents", "4,000"), ("losses_reduce_other_income", "false"), ("item_ids", rent.Id)];
        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, typed), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, typed), Ct);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var now = await home.GetAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental");
        Assert.Equal((loan.Id, 400000L, false, rent.Id), (now.LoanAccountId, now.CapitalWorksYearlyCents, now.LossesReduceOtherIncome, Assert.Single(now.ItemIds)));
        Assert.Contains("No, it waits for later rent", await browser.ReadPageAsync(page));
        using var removed = await browser.SendFormAsync(page, action + "/remove");
        Assert.Contains("A home you live in needs nothing here.", await browser.ReadPageAsync(page));
    }

    [Fact]
    public async Task Assumptions_are_changed_and_put_back()
    {
        (string, string)[] Typed(string inflation) =>
        [
            ("inflation_bp", inflation), ("wage_growth_bp", "3"), ("property_growth_bp", "3"), ("shares_growth_bp", "6"), ("super_growth_bp", "6"),
            ("vehicle_growth_bp", "-15"), ("years", "10"), ("settlement_day", "31"), ("settlement_month", "10"),
        ];
        const string change = $"{Assumptions}/change";
        var old = await browser.ReadPageAsync(change);

        using var wrong = await browser.SendFormAsync(Assumptions, change, Typed("99"));
        Assert.Contains("Enter a rate from 0% to 50%.", await wrong.ReadHtmlAsync());
        using var saved = await browser.SendAsync(Pages.FormRequest(old, change, Typed("2.75")), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), change, Typed("4")), Ct);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("2.75% a year, not the usual 2.5%", await browser.ReadPageAsync(Assumptions));
        using var reset = await browser.SendFormAsync(Assumptions, $"{Assumptions}/reset");
        Assert.Equal((250, 5), await InForceAsync());

        async Task<(int, int)> InForceAsync()
        {
            var now = (await home.GetAsync<GetAssumptionsResponse>("/prospera/v1/forecast/assumptions")).Assumptions;
            return (now.InflationBp, now.Years);
        }
    }

    [Fact]
    public async Task Deductions_say_how_the_standard_one_counts()
    {
        var action = $"{Assumptions}/people/{home.Alex.Id}/deductions";
        var old = await browser.ReadPageAsync(action);
        Assert.Contains("We already allow $1,000 for work expenses. Enter work deductions only if yours come to more.", old);
        Assert.Contains("or plus $1,000 if those are less", old);
        Assert.Contains("The $1,000 for work expenses", await browser.ReadPageAsync(Assumptions));

        using var wrong = await browser.SendFormAsync(Assumptions, action, ("other_deductions_yearly_cents", "-5"));
        Assert.Contains("Enter an amount without a minus sign.", await wrong.ReadHtmlAsync());
        using var saved = await browser.SendAsync(Pages.FormRequest(old, action, ("other_deductions_yearly_cents", "1,300")), Ct);
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), action, ("other_deductions_yearly_cents", "1,400")), Ct);

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("$1,300.00 a year, instead of the $1,000", await browser.ReadPageAsync(Assumptions));
    }

    [Fact]
    public async Task Figures_that_are_not_confirmed_are_marked()
    {
        var html = await browser.ReadPageAsync(Assumptions);

        foreach (var figure in new[] { "$32,500", "$270,830" })
        {
            var row = html[html.IndexOf(figure, StringComparison.Ordinal)..];
            Assert.Contains("Not confirmed", row[..row.IndexOf("</tr>", StringComparison.Ordinal)]);
        }
        Assert.Contains("tax in later years is probably overstated", html);
    }
}
