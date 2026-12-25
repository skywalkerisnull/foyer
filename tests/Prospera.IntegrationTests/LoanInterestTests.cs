using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using Prospera.Tests.Excel;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// The interest check through the API and on its page, on 5 December 2026. A home loan of $500,000 is charged and repaid $3,300 on
/// each 1st, and an offset account of $40,000 gains $1,000 on each 22nd. The figures are from the script named in
/// InterestCheckerTests, with three errors planted: April at 6.34%, not 6.09%; May without the offset; and $3.70 on August's.
/// </summary>
[Collection(ProsperaCollection.Name)]
public sealed class LoanInterestTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static readonly long[] Charged = [237760, 213887, 235648, 236407, 256567, 225248, 222175, 221514, 213020, 219033, 210966];
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new(2026, 12, 5));
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        everyday = await home.AddAsync(opening: 10_000_000);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private async Task<Account> AddAsync(AccountKind kind, string name, long opening)
    {
        var request = home.NewAccount(kind, opening);
        (request.Name, request.Source) = (name, BalanceSource.Transactions);
        return await home.AddAsync(request);
    }

    private Task<AccountTerms> EnterAsync(Account loan, Account? offset, params (Google.Type.Date From, int Bp)[] rates)
    {
        var terms = new LoanTerms
        {
            RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1), RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 2, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1,
            Rates = { rates.Select(r => new RateStep { From = r.From, RateBp = r.Bp }) },
        };
        if (offset is not null) terms.OffsetAccountIds.Add(offset.Id);
        return home.PutAsync<AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = terms });
    }

    private Task<CheckLoanInterestResponse> CheckAsync(Account loan) => home.GetAsync<CheckLoanInterestResponse>($"/v1/accounts/{loan.Id}/interestCheck");

    private async Task<(Account Loan, Account Offset)> AddHomeLoanAsync()
    {
        var (loan, offset) = (await AddAsync(AccountKind.Mortgage, "Home loan", -50_000_000), await AddAsync(AccountKind.Offset, "Rainy offset", 4_000_000));
        foreach (var month in Enumerable.Range(1, 11)) await home.SpendAsync(offset, Day(2026, month, 22), 100_000, "Saved");
        foreach (var (index, cents) in Charged.Index())
        {
            await home.SpendAsync(loan, Day(2026, index + 2, 1), -cents, "Interest charged");
            await home.SpendAsync(loan, Day(2026, index + 2, 1), 330_000, "Repayment");
        }

        await EnterAsync(loan, offset, (Day(2026, 1, 1), 609), (Day(2026, 7, 1), 584));
        return (loan, offset);
    }

    [Fact]
    public async Task Planted_errors_are_found_and_the_right_months_left_alone()
    {
        var (loan, offset) = await AddHomeLoanAsync();

        var check = await CheckAsync(loan);

        Assert.Equal((InterestCheckBlock.Unspecified, 11), (check.Block, check.Charges.Count));
        Assert.Equal([offset.Id], check.OffsetAccountIds);
        Assert.Empty(check.Gaps);
        Assert.Equal([3, 4, 7], check.Charges.Index().Where(c => c.Item.State == InterestChargeState.Out).Select(c => c.Index));
        Assert.All(check.Charges.Where(c => c.State != InterestChargeState.Out), c => Assert.Equal((InterestChargeState.Right, 0L), (c.State, c.DifferenceCents)));

        var (rate, ignored, odd) = (check.Charges[3], check.Charges[4], check.Charges[7]);
        Assert.Equal((227_085L, InterestCauseKind.OtherRate, 634), (rate.ExpectedCents, rate.Cause.Kind, rate.Cause.RateBp));
        Assert.Equal((233_642L, InterestCauseKind.OffsetIgnored, offset.Id), (ignored.ExpectedCents, ignored.Cause.Kind, Assert.Single(ignored.Cause.AccountIds)));
        Assert.Equal((221_144L, 370L, null), (odd.ExpectedCents, odd.DifferenceCents, odd.Cause));
        Assert.Equal(93_22 + 229_25 + 3_70, check.OverchargedCents);

        // Every figure can be made again from the stretches, as a spreadsheet would.
        Assert.All(check.Charges, c =>
        {
            Assert.Equal(c.Days, c.Stretches.Sum(s => s.Days));
            Assert.All(c.Stretches, s => Assert.Equal(Math.Max(0, s.OwedCents - s.OffsetCents) * s.RateBp * s.Days, s.InterestUnits));
            Assert.Equal(c.ExpectedCents, (long)Math.Round(c.Stretches.Sum(s => s.InterestUnits) / 3_650_000m, MidpointRounding.AwayFromZero));
        });
    }

    [Fact]
    public async Task The_page_shows_each_charge_with_its_working()
    {
        var (loan, _) = await AddHomeLoanAsync();

        Assert.Contains($"href=\"/accounts/{loan.Id}/interest\"", await browser.ReadPageAsync($"/accounts/{loan.Id}"));
        var words = Pages.Words(await browser.ReadPageAsync($"/accounts/{loan.Id}/interest"));

        Assert.Contains("3 charges are out by more than rounding", words);
        Assert.Contains("Overcharged in all $326.17", words);
        Assert.Contains("strong hint, not proof", words);
        Assert.Contains("1 May 2026 30 6.09% $2,364.07 $2,270.85 $93.22 too much Likely cause: the charge is what it would be if the rate was 6.34%, not 6.09%.", words);
        Assert.Contains("if Rainy offset wasn't taken off what was owed.", words);
        Assert.Contains("$3.70 too much No cause was found.", words);
        // January by hand: 460,000 for 21 nights and 459,000 for 10, at 6.09%.
        Assert.Contains("1 Jan 2026 to 21 Jan 2026 21 $500,000.00 $40,000.00 6.09% $1,611.7644", words);
        Assert.Contains("22 Jan 2026 to 31 Jan 2026 10 $500,000.00 $41,000.00 6.09% $765.8384", words);
        Assert.Contains("In all $2,377.6027, which rounds to $2,377.60", words);
    }

    [Fact]
    public async Task The_workbook_holds_what_the_api_found()
    {
        var (loan, _) = await AddHomeLoanAsync();
        // Given back for something else: no charge is out by this.
        await home.SpendAsync(loan, Day(2026, 11, 20), 12_34, "Interest adjustment");
        var check = await CheckAsync(loan);
        Assert.Equal((326_17 - 12_34, 1), (check.OverchargedCents, check.Corrections.Count));

        Assert.Contains($"href=\"/export/accounts/{loan.Id}/interest\"", await browser.ReadPageAsync($"/accounts/{loan.Id}/interest"));
        using var response = await browser.GetAsync($"/export/accounts/{loan.Id}/interest", TestContext.Current.CancellationToken);
        Assert.Equal("prospera-loan-interest-2026-12-05.xlsx", response.Content.Headers.ContentDisposition!.FileName);
        var file = new ExcelFile(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["Summary", "Charges", "Working", "Corrections"], file.Names);
        Assert.Equal(check.Charges.Select(c => ((DateOnly?)c.ChargedOn.ToDay(), (long?)c.ChargedCents, (long?)c.ExpectedCents, (long?)c.DifferenceCents, (long?)c.ToleranceCents, $"{c.Days}")),
            file["Charges"].Rows.Select(r => (r["Charged on"].Day, r["Bank charged"].Cents, r["Should be"].Cents, r["Difference"].Cents, r["Allowed for rounding"].Cents, r["Days"].Text)));
        Assert.Equal([3, 4, 7], file["Charges"].Rows.Index().Where(r => r.Item["Result"].Text == "Out").Select(r => r.Index));
        Assert.Equal(326_17, file["Charges"].Totals["In the total"].Cents);
        Assert.Equal(check.Charges.Sum(c => c.Stretches.Count), file["Working"].Rows.Count);
        Assert.Equal("Overcharged in all", file["Summary"]["A10"].Text);
        Assert.Equal(check.OverchargedCents, file["Summary"]["B10"].Cents);

        var everything = new ExcelFile(await browser.GetByteArrayAsync("/export/everything", TestContext.Current.CancellationToken));
        var row = Assert.Single(everything["Loan interest"].Rows);
        Assert.Equal(("Home loan", "8", "3", "0", check.OverchargedCents), (row["Loan"].Text, row["Right"].Text, row["Out by more than rounding"].Text, row["Can't be checked"].Text, row["Overcharged in all"].Cents));
    }

    [Fact]
    public async Task What_the_records_lack_is_never_an_error()
    {
        var (loan, offset) = await AddHomeLoanAsync();
        // Only today's rate, as people first enter it.
        await home.PutAsync<AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Version = (await home.GetAsync<AccountTerms>($"/v1/accounts/{loan.Id}/terms")).Version,
            Loan = new()
            {
                RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1), RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 2, 1), PaidFromAccountId = everyday.Id,
                Rates = { new RateStep { From = Day(2026, 10, 1), RateBp = 584 } }, OffsetAccountIds = { offset.Id },
            },
        });

        var check = await CheckAsync(loan);

        // From July's on, the rate assumed is the right one. $3.70 out can't be put on the bank at a rate that nobody entered.
        Assert.Equal(0, check.OverchargedCents);
        Assert.DoesNotContain(check.Charges, c => c.State == InterestChargeState.Out);
        Assert.Equal((InterestUnknownReason.NoRate, true, 609), (check.Charges[1].UnknownReason, check.Charges[1].RateAssumed, check.Charges[1].ImpliedRateBp));
        Assert.Equal((InterestChargeState.Right, true), (check.Charges[6].State, check.Charges[6].RateAssumed));
        Assert.Contains("No rate is entered for before 1 Oct 2026.", Pages.Words(await browser.ReadPageAsync($"/accounts/{loan.Id}/interest")));
    }

    [Fact]
    public async Task Interest_is_told_by_its_words_or_its_category()
    {
        // $20,000 at 7.3% is exactly $4 a day.
        var loan = await AddAsync(AccountKind.CarLoan, "Car loan", -2_000_000);
        await EnterAsync(loan, null, (Day(2026, 1, 1), 730));
        Assert.Equal(InterestCheckBlock.NoCharges, (await CheckAsync(loan)).Block);
        Assert.Contains("No interest charges found", await browser.ReadPageAsync($"/accounts/{loan.Id}/interest"));

        var interest = (await home.GetAsync<ListCategoriesResponse>("/v1/categories")).Categories.Single(c => c.Name == "Loan interest");
        await home.SpendAsync(loan, Day(2026, 2, 1), -124_00, "Monthly charge", interest.Id);
        await home.SpendAsync(loan, Day(2026, 2, 1), 124_00, "Interest payment received");
        await home.SpendAsync(loan, Day(2026, 2, 10), -300_00, "Interest rate lock fee");
        await home.SpendAsync(loan, Day(2026, 2, 10), 300_00, "Repayment");
        await home.SpendAsync(loan, Day(2026, 3, 1), -132_00, "INTEREST");
        await home.SpendAsync(loan, Day(2026, 3, 20), 20_00, "Interest adjustment");

        var check = await CheckAsync(loan);

        Assert.Equal([124_00, 132_00], check.Charges.Select(c => c.ChargedCents));
        // $4 for 28 days is $112. The bank gave the other $20 back.
        Assert.Equal((InterestChargeState.Right, 112_00L, 20_00L, 0L), (check.Charges[1].State, check.Charges[1].ExpectedCents, check.Charges[1].CorrectedCents, check.Charges[1].DifferenceCents));
        Assert.Empty(check.Corrections);
    }

    [Fact]
    public async Task A_loan_that_cannot_be_checked_says_why()
    {
        var request = home.NewAccount(AccountKind.OtherLoan);
        request.Source = BalanceSource.Values;
        var valued = await home.AddAsync(request);
        Assert.Equal(InterestCheckBlock.FromValues, (await CheckAsync(valued)).Block);
        Assert.Contains("comes from values you record", await browser.ReadPageAsync($"/accounts/{valued.Id}/interest"));

        var unrated = await AddAsync(AccountKind.OtherLoan, "Loan", -100_000);
        Assert.Equal(InterestCheckBlock.NoRate, (await CheckAsync(unrated)).Block);
        Assert.Contains("Enter its rate and term", await browser.ReadPageAsync($"/accounts/{unrated.Id}/interest"));

        using var refused = await browser.GetAsync($"/export/accounts/{unrated.Id}/interest", TestContext.Current.CancellationToken);
        Assert.Equal($"/accounts/{unrated.Id}/interest", refused.Headers.Location!.OriginalString);
        var everything = new ExcelFile(await browser.GetByteArrayAsync("/export/everything", TestContext.Current.CancellationToken));
        Assert.Contains("It has no rate yet.", everything["Loan interest"].Rows.Select(r => r["Note"].Text));

        await home.Client.CallRawAsync(HttpMethod.Get, $"/v1/accounts/{everyday.Id}/interestCheck").AssertRefusedAsync(StatusCode.NotFound);
        Assert.DoesNotContain("/interest\"", await browser.ReadPageAsync($"/accounts/{everyday.Id}"));
    }
}
