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
        return home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = terms });
    }

    private Task<CheckLoanInterestResponse> CheckAsync(Account loan) => home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");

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
            Assert.All(c.Stretches, s => Assert.Equal(365, s.DaysInYear));
            Assert.Equal(c.ExpectedCents, (long)Math.Round(c.Stretches.Sum(s => s.InterestUnits) / 3_650_000m, MidpointRounding.AwayFromZero));
        });
    }

    [Fact]
    public async Task Only_what_a_later_statement_holds_counts_as_carried_over()
    {
        var (loan, offset) = await AddHomeLoanAsync();
        // A deposit entered twice the day before the statement. The bank had it once.
        var twice = await home.SpendAsync(offset, Day(2026, 8, 30), 100_000, "Saved");
        async Task ReconcileAsync(Google.Type.Date date, long cents, Func<ReconcileLine, bool> tick)
        {
            var started = await home.PostAsync<Reconciliation>($"/prospera/v1/accounts/{offset.Id}/reconciliation", new StartReconciliationRequest { StatementDate = date, ClosingCents = cents });
            var read = await home.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{offset.Id}/reconciliation");
            await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{started.Id}:tick",
                new TickTransactionsRequest { Ticked = true, TransactionIds = { read.Lines.Where(tick).Select(l => l.TransactionId) } });
            var version = (await home.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{offset.Id}/reconciliation")).Open.Version;
            await home.PostAsync<FinishReconciliationResponse>($"/prospera/v1/reconciliations/{started.Id}:finish", new FinishReconciliationRequest { Version = version });
        }

        await ReconcileAsync(Day(2026, 8, 31), 4_800_000, l => l.TransactionId != twice.Id);

        // The records don't match the statement while it is in them, so the bank isn't blamed for what follows from it.
        var check = await CheckAsync(loan);
        Assert.All(new[] { check.Charges[3], check.Charges[4] }, c => Assert.Equal(InterestUnknownReason.StatementDiffers, c.UnknownReason));
        Assert.DoesNotContain(check.Charges, c => c.State == InterestChargeState.Out);

        // Now the next statement has it: it was carried over, and the one before agrees.
        await ReconcileAsync(Day(2026, 9, 30), 5_000_000, _ => true);
        var after = await CheckAsync(loan);
        Assert.All(new[] { after.Charges[3], after.Charges[4] }, c => Assert.Equal(InterestChargeState.Out, c.State));
    }

    [Fact]
    public async Task The_page_shows_each_charge_with_its_working()
    {
        var (loan, _) = await AddHomeLoanAsync();

        Assert.Contains($"href=\"/prospera/accounts/{loan.Id}/interest\"", await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}"));
        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));

        Assert.Contains("3 charges are out by more than rounding", words);
        Assert.Contains("Differences found, if your records and rates are complete $326.17 too much", words);
        Assert.Contains("strong hint, not proof", words);
        Assert.Matches("1 May 2026 30 days at 6\\.09% Charged \\$2,364\\.07, should be \\$2,270\\.85 \\$93\\.22 too much ((?!should be).)*Likely cause: the charge is what it would be if the rate was 6\\.34%, not 6\\.09%\\.", words);
        Assert.Contains("if Rainy offset wasn't taken off what was owed.", words);
        Assert.Matches("\\$3\\.70 too much ((?!should be).)*No cause was found\\.", words);
        // January by hand: 460,000 for 21 nights and 459,000 for 10, at 6.09%.
        Assert.Contains("1 Jan 2026 to 21 Jan 2026 21 $500,000.00 $40,000.00 6.09% $1,611.7644", words);
        Assert.Contains("22 Jan 2026 to 31 Jan 2026 10 $500,000.00 $41,000.00 6.09% $765.8384", words);
        Assert.Contains("In all $2,377.6027, which rounds to $2,377.60", words);
    }

    [Fact]
    public async Task A_rate_that_was_typed_wrong_is_asked_about_first()
    {
        var loan = await AddAsync(AccountKind.CarLoan, "Car loan", -2_000_000);
        // $20,000 at 7.3% is $4 a day, and each charge is repaid at once.
        foreach (var (month, cents) in new[] { (2, 124_00), (3, 112_00), (4, 124_00), (5, 120_00) })
        {
            await home.SpendAsync(loan, Day(2026, month, 1), -cents, "Interest");
            await home.SpendAsync(loan, Day(2026, month, 1), cents, "Repayment");
        }

        await EnterAsync(loan, null, (Day(2026, 1, 1), 370));

        var check = await CheckAsync(loan);
        Assert.Equal((false, 0L, InterestPatternKind.Rate, 730), (check.HasTotal, check.OverchargedCents, Assert.Single(check.Patterns).Kind, check.Patterns[0].RateBp));
        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
        Assert.Contains("3 charges for 1 Feb 2026 to 30 Apr 2026 all fit 7.3%. At the 3.7% you entered, they are $175.56 too much together.", words);
        Assert.Contains("If it says 7.3%, correct the rate here. If it says 3.7%, ask the bank to explain and refund the difference.", words);
        // They have their amounts, and not beside what doesn't mean that the bank is wrong.
        Assert.Contains("Waiting on the rate 3 These fit another rate, as it says at the top.", words);
        Assert.Contains("Can't be checked 1", words);
        Assert.DoesNotContain("Differences found", words);

        // The workbook says the same, and has no total until someone says that the rate is settled.
        var file = new ExcelFile(await browser.GetByteArrayAsync($"/prospera/export/accounts/{loan.Id}/interest", TestContext.Current.CancellationToken));
        Assert.Contains("all fit 7.3%", file["Summary"]["A2"].Text);
        Assert.Equal(["Can't be checked", "Waiting on the rate", "Waiting on the rate", "Waiting on the rate"], file["Charges"].Rows.Select(r => r["Result"].Text));
        Assert.All(file["Charges"].Rows, r => Assert.NotEqual("Yes", r["Count it?"].Text));
        Assert.Equal(("Is the rate settled?", "No"), (file["Summary"]["A11"].Text, file["Summary"]["B11"].Text));
        Assert.Equal("No total until the rate is settled", file["Summary"]["B13"].Text);
    }

    [Fact]
    public async Task A_first_charge_that_does_not_fit_is_said_beside_the_rest_being_right()
    {
        var loan = await AddAsync(AccountKind.CarLoan, "Car loan", -2_000_000);
        // $20,000 at 7.3% is $4 a day, and the first charge is $20 more than January comes to.
        foreach (var (month, cents) in new[] { (2, 144_00), (3, 112_00), (4, 124_00), (5, 120_00) })
        {
            await home.SpendAsync(loan, Day(2026, month, 1), -cents, "Interest");
            await home.SpendAsync(loan, Day(2026, month, 1), cents, "Repayment");
        }

        await EnterAsync(loan, null, (Day(2026, 1, 1), 730));

        const string First = "The first charge in your records, on 1 Feb 2026, doesn't fit, and nothing shows which days it covers. If they are 1 Jan 2026 to 31 Jan 2026, it is $20.00 too much. That isn't in a total.";
        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
        Assert.Contains($"All 3 charges that can be checked are right {First}", words);
        Assert.Contains("If they are 1 Jan 2026 to 31 Jan 2026, and your records for then are complete, it is $20.00 too much. Look for the days on its statement, and ask the bank if it is still out.", words);
        Assert.DoesNotContain("something from you", words);

        var file = new ExcelFile(await browser.GetByteArrayAsync($"/prospera/export/accounts/{loan.Id}/interest", TestContext.Current.CancellationToken));
        Assert.Equal(First, file["Summary"]["A2"].Text);
        Assert.Equal((20_00L, "No", "Can't be checked", 0L), (file["Charges"].Rows[0]["Difference"].Cents, file["Charges"].Rows[0]["Count it?"].Text, file["Charges"].Rows[0]["Result"].Text, file["Charges"].Totals["In the total"].Cents));
    }

    [Fact]
    public async Task An_offset_that_never_moves_hides_nothing()
    {
        // $500,000 with $50,000 in an offset that never moves, which the bank didn't count from April to September 2025. The figures
        // are from the script named in InterestCheckerTests.
        var requests = new[] { (AccountKind.Mortgage, "Home loan", -50_000_000L), (AccountKind.Offset, "Rainy day", 5_000_000L) }.Select(a =>
        {
            var request = home.NewAccount(a.Item1, a.Item3);
            (request.Name, request.Source, request.OpeningDate) = (a.Item2, BalanceSource.Transactions, Day(2025, 1, 1));
            return request;
        }).ToList();
        var (loan, offset) = (await home.AddAsync(requests[0]), await home.AddAsync(requests[1]));
        foreach (var (index, cents) in new long[] { 232755, 209776, 231630, 248693, 256562, 247918, 255758, 255374, 246762, 228696, 220811, 227607 }.Index())
        {
            var on = new DateOnly(2025, 2, 1).AddMonths(index);
            await home.SpendAsync(loan, Day(on.Year, on.Month, 1), -cents, "Interest charged");
            await home.SpendAsync(loan, Day(on.Year, on.Month, 1), 330_000, "Repayment");
        }

        await EnterAsync(loan, offset, (Day(2025, 1, 1), 609));

        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
        Assert.Contains("6 charges don't fit, and need something from you", words);
        Assert.DoesNotContain("charges that can be checked are right", words);
        Assert.Contains("1 May 2025 This doesn't fit: $250.27 too much if nothing has moved in Rainy day since 1 January 2025. Import a newer file or, if there is nothing newer, record its balance from a statement.", words);
        Assert.Contains("Waiting on an offset's records 6", words);
        Assert.DoesNotContain("Can't be checked", words);
        Assert.Equal(2, words.Split("$1,526.66 too much").Length);
        Assert.DoesNotContain("Differences found", words);

        // The workbook says the same, and adds up the same without a total.
        var file = new ExcelFile(await browser.GetByteArrayAsync($"/prospera/export/accounts/{loan.Id}/interest", TestContext.Current.CancellationToken));
        var summary = Enumerable.Range(1, 30).Select(i => (Label: file["Summary"][$"A{i}"].Text, Value: file["Summary"][$"B{i}"])).ToList();
        Assert.Contains(summary, l => l.Label.StartsWith("6 charges don't fit, and need something from you.", StringComparison.Ordinal));
        Assert.Equal(1_526_66, summary.Single(l => l.Label == "Waiting on an offset's records, added up and not in the total").Value.Cents);
        Assert.Equal(0, file["Charges"].Totals["In the total"].Cents);
        Assert.Equal(6, file["Charges"].Rows.Count(r => r["Result"].Text == "Waiting on an offset's records" && r["Note"].Text.StartsWith("This doesn't fit: $25", StringComparison.Ordinal)));

        // Doing what it asks for settles it.
        await home.PutAsync<RecordedValue>($"/prospera/v1/accounts/{offset.Id}/values", new RecordValueRequest { Date = Day(2026, 12, 1), AmountCents = 5_000_000 });
        var check = await CheckAsync(loan);
        Assert.Equal((true, 1_526_66L, 6), (check.HasTotal, check.OverchargedCents, check.Charges.Count(c => c.Cause?.Kind == InterestCauseKind.OffsetIgnored)));
    }

    [Fact]
    public async Task Records_that_look_out_become_differences_once_statements_agree()
    {
        // $20,000 at 7.3% is $4 a day, and the bank takes $2 more each month, as if $330 more were owed.
        var loan = await AddAsync(AccountKind.CarLoan, "Car loan", -2_000_000);
        foreach (var (month, cents) in new[] { (2, 124_00), (3, 114_00), (4, 126_00), (5, 122_00), (6, 126_00) })
        {
            await home.SpendAsync(loan, Day(2026, month, 1), -cents, "Interest");
            await home.SpendAsync(loan, Day(2026, month, 1), cents, "Repayment");
        }

        await EnterAsync(loan, null, (Day(2026, 1, 1), 730));

        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
        Assert.Contains("Check your records first Your records look out by about $33", words);
        Assert.Contains("4 charges fit if $33", words);
        Assert.Contains("As your records are, they are $8.00 too much together.", words);
        Assert.Contains("If they all agree, record the statement balances here and this page will show these as differences to ask the bank about.", words);

        await home.PutAsync<RecordedValue>($"/prospera/v1/accounts/{loan.Id}/values", new RecordValueRequest { Date = Day(2026, 12, 1), AmountCents = -2_000_000 });

        var check = await CheckAsync(loan);
        Assert.Equal((0, true, 8_00L), (check.Patterns.Count, check.HasTotal, check.OverchargedCents));
    }

    [Fact]
    public async Task A_second_charge_a_stale_offset_and_a_statement_are_not_blamed_on_the_bank()
    {
        var (loan, offset) = await AddHomeLoanAsync();
        // November's again a week later, and $50 more in December, when the offset has no record since 22 November.
        await home.SpendAsync(loan, Day(2026, 11, 8), -219_033, "Interest charged");
        await home.SpendAsync(loan, Day(2026, 11, 8), 219_033, "Reversed by hand");
        await home.SpendAsync(loan, Day(2026, 12, 1), -50_00, "Interest charged");

        var check = await CheckAsync(loan);
        Assert.Equal([InterestUnknownReason.ExtraCharge, InterestUnknownReason.OffsetRecordsStop], check.Charges.Where(c => c.State == InterestChargeState.Unknown).Select(c => c.UnknownReason));
        Assert.Equal(326_17, check.OverchargedCents);
        var words = Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
        Assert.Contains("1 charge doesn't fit, and needs something from you", words);
        Assert.Contains("1 charge came soon after another", words);
        Assert.Contains("$50.00 too much if nothing has moved in", words);
        Assert.Contains("This may be a second charge for the same days, or a repeated row in your records.", words);

        var book = new ExcelFile(await browser.GetByteArrayAsync($"/prospera/export/accounts/{loan.Id}/interest", TestContext.Current.CancellationToken));
        Assert.Equal(["Soon after another", "Waiting on an offset's records"], book["Charges"].Rows.Where(r => r["Count it?"].Text == "No").Select(r => r["Result"].Text));
        Assert.Equal(check.OverchargedCents, book["Charges"].Totals["In the total"].Cents);

        // A statement for August that differs takes that month's $3.70 out of it.
        await home.PutAsync<RecordedValue>($"/prospera/v1/accounts/{offset.Id}/values", new RecordValueRequest { Date = Day(2026, 6, 30), AmountCents = 4_600_000 });
        await home.PutAsync<RecordedValue>($"/prospera/v1/accounts/{offset.Id}/values", new RecordValueRequest { Date = Day(2026, 8, 31), AmountCents = 4_700_000 });
        Assert.Equal((InterestUnknownReason.StatementDiffers, 322_47L), ((check = await CheckAsync(loan)).Charges[7].UnknownReason, check.OverchargedCents));
    }

    [Fact]
    public async Task The_workbook_holds_what_the_api_found()
    {
        var (loan, _) = await AddHomeLoanAsync();
        // Given back for something else: no charge is out by this.
        await home.SpendAsync(loan, Day(2026, 11, 20), 12_34, "Interest adjustment");
        var check = await CheckAsync(loan);
        Assert.Equal((326_17 - 12_34, 1), (check.OverchargedCents, check.Corrections.Count));

        Assert.Contains($"href=\"/prospera/export/accounts/{loan.Id}/interest\"", await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
        using var response = await browser.GetAsync($"/prospera/export/accounts/{loan.Id}/interest", TestContext.Current.CancellationToken);
        Assert.Equal("prospera-loan-interest-2026-12-05.xlsx", response.Content.Headers.ContentDisposition!.FileName);
        var file = new ExcelFile(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["Summary", "Charges", "Working", "Corrections"], file.Names);
        Assert.Equal(check.Charges.Select(c => ((DateOnly?)c.ChargedOn.ToDay(), (long?)c.ChargedCents, (long?)c.ExpectedCents, (long?)c.DifferenceCents, (long?)c.ToleranceCents, $"{c.Days}")),
            file["Charges"].Rows.Select(r => (r["Charged on"].Day, r["Bank charged"].Cents, r["Should be"].Cents, r["Difference"].Cents, r["Allowed for rounding"].Cents, r["Days"].Text)));
        Assert.Equal([3, 4, 7], file["Charges"].Rows.Index().Where(r => r.Item["Result"].Text == "Out").Select(r => r.Index));
        Assert.Equal(326_17, file["Charges"].Totals["In the total"].Cents);
        Assert.Equal(check.Charges.Sum(c => c.Stretches.Count), file["Working"].Rows.Count);
        Assert.Equal("Differences found, if your records and rates are complete", file["Summary"]["A10"].Text);
        Assert.Equal(check.OverchargedCents, file["Summary"]["B10"].Cents);

        var everything = new ExcelFile(await browser.GetByteArrayAsync("/prospera/export/everything", TestContext.Current.CancellationToken));
        var row = Assert.Single(everything["Loan interest"].Rows);
        Assert.Equal(("Home loan", "8", "3", "0", check.OverchargedCents), (row["Loan"].Text, row["Right"].Text, row["Out by more than rounding"].Text, row["Can't be checked"].Text, row["Differences found"].Cents));
    }

    [Fact]
    public async Task What_the_records_lack_is_never_an_error()
    {
        var (loan, offset) = await AddHomeLoanAsync();
        // Only today's rate, as people first enter it.
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Version = (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms")).Version,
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
        Assert.Contains("No rate is entered for before 1 Oct 2026.", Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest")));
    }

    [Fact]
    public async Task Interest_is_told_by_its_words_or_its_category()
    {
        // $20,000 at 7.3% is exactly $4 a day.
        var loan = await AddAsync(AccountKind.CarLoan, "Car loan", -2_000_000);
        await EnterAsync(loan, null, (Day(2026, 1, 1), 730));
        Assert.Equal(InterestCheckBlock.NoCharges, (await CheckAsync(loan)).Block);
        Assert.Contains("No interest charges found", await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));

        var interest = (await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Name == "Loan interest");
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
        Assert.Contains("comes from values you record", await browser.ReadPageAsync($"/prospera/accounts/{valued.Id}/interest"));

        var unrated = await AddAsync(AccountKind.OtherLoan, "Loan", -100_000);
        Assert.Equal(InterestCheckBlock.NoRate, (await CheckAsync(unrated)).Block);
        Assert.Contains("Enter its rate and term", await browser.ReadPageAsync($"/prospera/accounts/{unrated.Id}/interest"));

        using var refused = await browser.GetAsync($"/prospera/export/accounts/{unrated.Id}/interest", TestContext.Current.CancellationToken);
        Assert.Equal($"/prospera/accounts/{unrated.Id}/interest", refused.Headers.Location!.OriginalString);
        var everything = new ExcelFile(await browser.GetByteArrayAsync("/prospera/export/everything", TestContext.Current.CancellationToken));
        Assert.Contains("It has no rate yet.", everything["Loan interest"].Rows.Select(r => r["Note"].Text));

        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/accounts/{everyday.Id}/interestCheck").AssertRefusedAsync(StatusCode.NotFound);
        Assert.DoesNotContain("/interest\"", await browser.ReadPageAsync($"/prospera/accounts/{everyday.Id}"));
    }
}
