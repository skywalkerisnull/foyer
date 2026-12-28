using System.Text.RegularExpressions;
using System.Net;
using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Adding a loan in one step and the pages about loans, where today is 28 December 2026. Each test has a database of its own.</summary>
public sealed class LoanTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private readonly ProsperaFactory host = fixture.OnNewDatabase(Today);
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!, offset = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        var request = home.NewJointAccount(opening: 20_000_00);
        request.Name = "Everyday";
        everyday = await home.AddAsync(request);
        request = home.NewJointAccount(AccountKind.Offset, 50_000_00);
        request.Name = "Rainy day";
        offset = await home.AddAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private CreateLoanRequest NewLoan() => new()
    {
        Name = "Home loan", Kind = AccountKind.Mortgage, OwedOn = Day(2026, 12, 1), OwedCents = 300_000_00,
        Owners = { new AccountOwner { PersonId = home.Alex.Id, BasisPoints = 10_000 } },
        Terms = new()
        {
            Rates = { new RateStep { From = Day(2026, 12, 1), RateBp = 584 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2050, 6, 30),
            RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 15), SetRepaymentCents = 2_500_00, PaidFromAccountId = everyday.Id, OffsetAccountIds = { offset.Id },
        },
    };

    private async Task<IReadOnlyList<Account>> LoansAsync() => [.. (await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts.Where(a => a.Kind == AccountKind.Mortgage)];

    private async Task<IReadOnlyList<RecurringItem>> ItemsAsync() => (await home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items;

    [Fact]
    public async Task A_loan_is_added_whole()
    {
        var loan = await home.PostAsync<Account>("/prospera/v1/loans", NewLoan());

        Assert.Equal((-300_000_00, BalanceSource.Transactions, true), (loan.BalanceCents, loan.Source, loan.IsDebt));
        var terms = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms");
        Assert.Equal((584, 2_500_00, offset.Id), (terms.Loan.Rates.Single().RateBp, terms.Loan.SetRepaymentCents, terms.Loan.OffsetAccountIds.Single()));
        var item = Assert.Single(await ItemsAsync());
        Assert.Equal(("Home loan repayment", RecurringKind.Transfer, everyday.Id, loan.Id, -2_500_00), (item.Name, item.Kind, item.AccountId, item.OtherAccountId, item.AmountCents));
        Assert.Equal((Day(2027, 1, 15), "HOME LOAN"), (item.NextDue, item.MatchText));
    }

    [Fact]
    public async Task Without_an_amount_there_is_no_recurring_repayment_and_without_terms_only_the_account()
    {
        var request = NewLoan();
        request.Terms.SetRepaymentCents = 0;
        await home.PostAsync<Account>("/prospera/v1/loans", request);
        Assert.Empty(await ItemsAsync());

        request = NewLoan();
        (request.Name, request.Terms) = ("Second", null);
        var second = await home.PostAsync<Account>("/prospera/v1/loans", request);
        Assert.Equal(AccountTerms.TermsOneofCase.None, (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{second.Id}/terms")).TermsCase);
    }

    [Fact]
    public async Task Everything_wrong_is_said_at_once_and_nothing_is_kept()
    {
        var request = NewLoan();
        request.Name = "";
        request.Terms.Rates[0].RateBp = 9_000;
        request.Terms.PaidFromAccountId = "";

        var refused = await home.PostRawAsync("/prospera/v1/loans", request).AssertRefusedAsync(StatusCode.InvalidArgument);

        var text = refused.GetRawText();
        foreach (var field in new[] { "\"name\"", "\"rates[0].rate_bp\"", "\"paid_from_account_id\"" }) Assert.Contains(field, text);
        Assert.Empty(await LoansAsync());
        Assert.Empty(await ItemsAsync());
    }

    [Fact]
    public async Task A_refused_repayment_takes_the_account_and_terms_with_it()
    {
        var request = NewLoan();
        // Only the recurring item has a rule about this text.
        request.MatchText = new string('x', 201);

        var refused = await home.PostRawAsync("/prospera/v1/loans", request).AssertRefusedAsync(StatusCode.InvalidArgument);

        Assert.Contains("\"match_text\"", refused.GetRawText());
        Assert.Empty(await LoansAsync());
        // The offset account is still free.
        request.MatchText = "";
        await home.PostAsync<Account>("/prospera/v1/loans", request);
    }

    [Fact]
    public async Task The_form_keeps_what_was_typed_then_adds_the_loan_and_the_pages_say_what_it_is()
    {
        (string, string)[] Typed(string rate) =>
        [
            ("purpose", "home"), ("name", "Home loan"), ("institution", "A Bank"), ("owners", home.Alex.Id), ("owed_cents", "300,000"), ("owed_on", "2026-12-01"),
            ("rates", rate), ("rate_type", "fixed"), ("fixed_until", "2028-07-01"), ("set_repayment_cents", "2,500"), ("repayment_frequency", "Monthly"),
            ("first_repayment", "2027-01-15"), ("paid_from_account_id", everyday.Id), ("term_ends", "2050-06-30"), ("repayment_type", "PrincipalAndInterest"), ("offset_account_ids", offset.Id),
        ];

        var refused = await browser.SendFormAsync("/prospera/loans/new", "/prospera/loans/add", Typed("90"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var html = await refused.ReadHtmlAsync();
        Assert.Contains("loans-add-rates-err", html);
        Assert.Contains("value=\"A Bank\"", html);
        Assert.Empty(await LoansAsync());

        var added = await browser.SendFormAsync("/prospera/loans/new", "/prospera/loans/add", Typed("5.84"));
        var loan = Assert.Single(await LoansAsync());
        Assert.Equal($"/prospera/accounts/{loan.Id}?added=loan", added.Headers.Location!.OriginalString);
        Assert.Contains("Loan added", Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}?added=loan")));

        var page = Pages.Words(await browser.ReadPageAsync("/prospera/loans"));
        foreach (var words in new[] { "Total owed $300,000.00", "5.84% a year, fixed until 1 Jul 2028", "$2,500.00 monthly, from Everyday", "Next due 15 Jan 2027", "Interest is charged on $250,000.00", "About ", "No interest charges were found." })
        {
            Assert.Contains(words, page);
        }

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/prospera/export/loans", TestContext.Current.CancellationToken)).StatusCode);

        await browser.SendFormAsync($"/prospera/accounts/{loan.Id}", $"/prospera/accounts/{loan.Id}/rate", ("rate", "6.09"), ("rate_from", "2027-02-01"));
        var rates = (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms")).Loan.Rates;
        Assert.Equal([584, 609], rates.Select(r => r.RateBp));
        Assert.Contains("Changes to 6.09% on 1 Feb 2027", Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}")));
    }

    [Fact]
    public async Task With_no_loans_the_page_offers_to_add_one_and_one_without_terms_says_what_it_lacks()
    {
        Assert.Contains("No loans yet", await browser.ReadPageAsync("/prospera/loans"));
        var car = home.NewJointAccount(AccountKind.CarLoan, -10_000_00);
        (car.Name, car.Source) = ("Car", BalanceSource.Transactions);
        await home.AddAsync(car);

        var html = await browser.ReadPageAsync("/prospera/loans");
        var page = Pages.Words(html);

        Assert.Contains("href=\"/prospera/recurring/add?kind=transfer\"", html);
        foreach (var words in new[] { "Not entered yet.", "Not in Bills and income yet.", "Not worked out without its rate and term", "It has no rate yet." }) Assert.Contains(words, page);
        Assert.DoesNotContain("Offset", page[page.IndexOf("Total owed", StringComparison.Ordinal)..]);
    }

    /// <summary>What two accounts pay into one loan every week shows as two repayments, whether or not they are in Bills and income.</summary>
    [Fact]
    public async Task Every_regular_repayment_shows_and_one_that_is_not_in_bills_can_be_added()
    {
        var rental = home.NewJointAccount(opening: 20_000_00);
        rental.Name = "Rental income";
        var rent = await home.AddAsync(rental);
        var home2 = home.NewJointAccount(AccountKind.Mortgage, -300_000_00);
        (home2.Name, home2.Source) = ("Home loan", BalanceSource.Transactions);
        var loan = await home.AddAsync(home2);
        foreach (var (from, cents, words) in new[] { (everyday, 750_00, "ONLINE HOME LOAN"), (rent, 300_00, "ONLINE RENT TO LOAN") })
        {
            for (var week = 0; week < 6; week++)
            {
                var day = Today.AddDays(-3 - 7 * week);
                var date = Day(day.Year, day.Month, day.Day);
                var (paid, received) = (await home.SpendAsync(from, date, -cents, words), await home.SpendAsync(loan, date, cents, words));
                if ((await home.ReadAsync(paid)).TransferTransactionId.Length == 0)
                    await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });
            }
        }

        var html = await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}");
        var page = Pages.Words(html);
        foreach (var words in new[] { "$750.00 weekly, from Everyday", "$300.00 weekly, from Rental income", "Together about $4,550.00 a month" }) Assert.Contains(words, page);
        var add = Assert.Single(Regex.Matches(html, "href=\"(/prospera/recurring/add\\?kind=transfer&from=[^\"]+)\"[^>]*Add the repayment from Rental income"));
        var form = await browser.ReadPageAsync(add.Groups[1].Value);
        Assert.Contains("300.00", form);
    }
}
