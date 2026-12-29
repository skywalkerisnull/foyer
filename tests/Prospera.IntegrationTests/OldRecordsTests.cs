using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Contract = Prospera.Contracts.V1;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What the forecast does with accounts whose latest file is weeks old. Each figure is worked out by hand.</summary>
public class OldRecordsTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday. The records of the old accounts end on Sunday 29 November, 28 days before yesterday.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static readonly DateOnly Ended = new(2026, 11, 29), Yesterday = new(2026, 12, 27);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Date On(DateOnly day) => Day(day.Year, day.Month, day.Day);

    private static Task<RunForecastResponse> RunAsync(Household home) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

    /// <summary>What is on the first day besides that day's own spending.</summary>
    private static async Task<List<(string Label, string Account, long Cents)>> FirstDayAsync(Household home) =>
        [.. (await new ProsperaApiClient(home.Client).ListForecastEventsAsync(new() { Years = 1, To = On(Today) }, Ct)).Events.Where(e => e.Kind != ForecastEventKind.Spending).Select(e => (e.Label, e.AccountId, e.AmountCents)).Order()];

    private static Task<Account> OpenAsync(Household home, string name, long opening = 0, AccountKind kind = AccountKind.Transaction, bool isSams = false)
    {
        var request = home.NewAccount(kind, opening);
        (request.Name, request.Source) = (name, BalanceSource.Transactions);
        if (isSams) request.Owners[0].PersonId = home.Sam.Id;
        return home.AddAsync(request);
    }

    /// <summary>The same each Sunday, so an account is old after a week.</summary>
    private static async Task WeeklyAsync(Household home, Account account, long cents, DateOnly last, int times, string text = "Any Market")
    {
        for (var week = times - 1; week >= 0; week--) await home.SpendAsync(account, On(last.AddDays(-7 * week)), cents, text);
    }

    private static async Task<RecurringItem> PayAsync(Household home, Account account, long cents = 3_000_00) => await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
    {
        Name = "Employer", Kind = RecurringKind.Income, AccountId = account.Id, PersonId = home.Alex.Id, AmountCents = cents, CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
        Frequency = Frequency.Fortnightly, FirstDue = Day(2026, 12, 4), MatchText = "Employer",
    });

    /// <summary>6%, over what is left to 2051, on the 5th of each month.</summary>
    private static Task RepaidFromAsync(Household home, Account loan, Account everyday) =>
        home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new Contract.RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = Contract.RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1),
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 2, 5), PaidFromAccountId = everyday.Id, ChargeDay = 1,
            },
        });

    /// <summary>$2,000 on the 5th of each of these months, on both accounts.</summary>
    private static async Task RepayAsync(Household home, Account everyday, Account loan, int first, int last)
    {
        for (var month = first; month <= last; month++)
        {
            var (left, arrived) = (await home.SpendAsync(everyday, Day(2026, month, 5), -2_000_00, "Home loan"), await home.SpendAsync(loan, Day(2026, month, 5), 2_000_00, "Repayment"));
            if ((await home.ReadAsync(left)).TransferTransactionId.Length == 0) await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
        }
    }

    [Fact]
    public async Task The_missing_weeks_are_filled_in_and_a_newer_file_that_shows_them_changes_nothing()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var everyday = await OpenAsync(home, "Everyday", 20_000_00);
        await WeeklyAsync(home, everyday, -700_00, Ended, 13);
        await PayAsync(home, everyday);

        var before = await RunAsync(home);

        // 28 days at 700 a week, and the pays of 4 and 18 December.
        Assert.Equal([("Employer", everyday.Id, 3_000_00), ("Employer", everyday.Id, 3_000_00), ("Usual spending since the last file", everyday.Id, -2_800_00)], await FirstDayAsync(home));
        var gap = Assert.Single(before.Gaps, g => g.Kind == ForecastGapKind.OldRecords);
        // 6,000 in less 2,800.
        Assert.Equal((28, 3_200_00), (gap.DaysFilled, gap.FilledCents));
        Assert.Contains("latest transaction is from 29 November 2026. The 28 days since are filled in", gap.Message);
        // The page says it once, under the graph.
        Assert.Contains("The days since the last file from Everyday are filled in with what was due and what is usual: $3,200.00 more in all.", await browser.GetStringAsync("/prospera/forecast", Ct));

        await WeeklyAsync(home, everyday, -700_00, Yesterday, 4);
        await home.SpendAsync(everyday, Day(2026, 12, 4), 3_000_00, "Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 18), 3_000_00, "Employer");
        var after = await RunAsync(home);

        Assert.Empty(await FirstDayAsync(home));
        Assert.DoesNotContain("filled in with what was due", await browser.GetStringAsync("/prospera/forecast", Ct));
        Assert.DoesNotContain(after.Gaps, g => g.Kind == ForecastGapKind.OldRecords);
        Assert.Equal(after.Points.Skip(1).Select(p => p.NetWorthCents), before.Points.Skip(1).Select(p => p.NetWorthCents));
        // 20,000 less 17 weeks at 700, with the two pays.
        Assert.Equal(14_100_00, after.Points[0].NetWorthCents);
    }

    [Fact]
    public async Task A_card_that_is_a_month_old_lacks_its_own_spending_and_no_other()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, card) = (await OpenAsync(home, "Everyday", 20_000_00), await OpenAsync(home, "Card", kind: AccountKind.CreditCard));
        await WeeklyAsync(home, everyday, -300_00, Yesterday, 13);
        await WeeklyAsync(home, card, -350_00, Ended, 9);

        var run = await RunAsync(home);

        // 300 + 350 a week. With the card's empty weeks counted it was (3,900 + 3,150) / 13 = 542.31.
        var spending = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal(650_00, spending.WeeklyCents);
        Assert.Contains("Card's records end on 29 November 2026, so its weeks after that aren't counted.", spending.Message);
        // Four weeks of the card's 350, on the account that all of the budget's money is counted on.
        Assert.Equal([("Usual spending since the last file", everyday.Id, -1_400_00)], await FirstDayAsync(home));
        Assert.Equal(card.Id, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OldRecords).AccountId);
    }

    /// <summary>The card was dropped four weeks ago and its $350 a week is on the everyday account since: the average is right, and nothing was spent on the card.</summary>
    [Fact]
    public async Task A_card_that_another_account_took_over_from_is_not_filled_in()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, card) = (await OpenAsync(home, "Everyday", 20_000_00), await OpenAsync(home, "Card", kind: AccountKind.CreditCard));
        await WeeklyAsync(home, everyday, -300_00, Yesterday, 13);
        await WeeklyAsync(home, everyday, -350_00, Yesterday, 4, "Another Market");
        await WeeklyAsync(home, card, -350_00, Ended, 9);

        var run = await RunAsync(home);

        // (13 x 300 + 4 x 350 + 9 x 350) / 13.
        Assert.Equal(650_00, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory).WeeklyCents);
        Assert.Empty(await FirstDayAsync(home));
        var gap = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OldRecords);
        Assert.Equal((card.Id, 0, 0), (gap.AccountId, gap.DaysFilled, gap.FilledCents));
        Assert.Contains("Other accounts seem to have taken over from it, so nothing was filled in.", gap.Message);
        // 20,000 less 13 weeks at 650.
        Assert.Equal(11_550_00, run.Points[0].NetWorthCents);
    }

    /// <summary>Half of the pay goes to each of two accounts, under the same words. The old one's half of 4 and 18 December isn't the other's.</summary>
    [Fact]
    public async Task Half_a_pay_on_another_account_hides_nothing_that_was_due()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (old, bank) = (await OpenAsync(home, "Old bank", 20_000_00), await OpenAsync(home, "New bank"));
        await WeeklyAsync(home, old, -1, Ended, 13);
        await PayAsync(home, old, 2_000_00);
        for (var on = new DateOnly(2026, 10, 9); on < Ended; on = on.AddDays(14)) await home.SpendAsync(old, On(on), 2_000_00, "Employer");
        for (var on = new DateOnly(2026, 10, 9); on < Today; on = on.AddDays(14)) await home.SpendAsync(bank, On(on), 2_000_00, "Employer");

        Assert.Equal([2_000_00, 2_000_00], (await FirstDayAsync(home)).Where(e => e.Label == "Employer").Select(e => e.Cents));
    }

    /// <summary>The pay of $4,000 goes to a new bank since the old one's file. Its item still has the old account.</summary>
    [Fact]
    public async Task A_pay_that_another_account_has_is_not_made_up()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (old, bank) = (await OpenAsync(home, "Old bank", 20_000_00), await OpenAsync(home, "New bank"));
        await WeeklyAsync(home, old, -700_00, Ended, 9);
        await WeeklyAsync(home, bank, -700_00, Yesterday, 4);
        await PayAsync(home, old, 4_000_00);
        await home.SpendAsync(bank, Day(2026, 12, 4), 4_000_00, "Employer");

        // That of the 18th is nowhere, so it is taken to have come. The item has the old account, so it doesn't know the one in the new bank: that is in the average of other money too, 4,000 / 13 = 307.69 a week,
        // on the account the budget uses most.
        Assert.Equal([("Employer", old.Id, 4_000_00), ("Other money in", old.Id, 307_69)], await FirstDayAsync(home));

        await home.SpendAsync(bank, Day(2026, 12, 18), 4_000_00, "Employer");

        // Neither is made up, and both are in that average: 8,000 / 13.
        Assert.Equal([("Other money in", old.Id, 615_38)], await FirstDayAsync(home));
        // 20,000 less 13 weeks at 700, and the two pays.
        Assert.Equal(18_900_00, (await RunAsync(home)).Points[0].NetWorthCents);
    }

    [Fact]
    public async Task A_transfer_that_one_account_shows_is_in_the_other_and_in_the_average_once()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home, "Everyday", 20_000_00), await OpenAsync(home, "Savings", kind: AccountKind.Savings));
        var api = new ProsperaApiClient(home.Client);
        for (var week = 12; week >= 0; week--)
        {
            var on = Yesterday.AddDays(-7 * week);
            var left = await home.SpendAsync(everyday, On(on), -100_00, "Moved");
            if (on > Ended)
            {
                await api.MarkTransferToAccountAsync(new() { TransactionId = left.Id, AccountId = savings.Id }, Ct);
                continue;
            }

            var arrived = await home.SpendAsync(savings, On(on), 100_00, "Moved");
            if ((await home.ReadAsync(left)).TransferTransactionId.Length == 0) await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
        }

        var run = await RunAsync(home);

        // All 13 left the everyday account, nine of them reached the savings account's records, and the four others are on their way there.
        Assert.Equal(100_00, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory).WeeklyCents);
        // Today is a Monday, when the average's own next one moves.
        Assert.Equal([.. Enumerable.Repeat(("Transfer with Everyday", savings.Id, 100_00L), 4)], (await FirstDayAsync(home)).Where(e => e.Label != "Transfers to Savings"));
    }

    /// <summary>13 weeks at 700 leave 10,900 of 20,000.</summary>
    [Fact]
    public async Task A_recorded_balance_has_the_weeks_before_it()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home, "Everyday", 20_000_00);
        await WeeklyAsync(home, everyday, -700_00, Ended, 13);
        await PayAsync(home, everyday);

        // Nothing moved until yesterday, whatever was due: the account is only quiet.
        await home.RecordAsync(everyday, On(Yesterday), 10_900_00);
        Assert.Empty(await FirstDayAsync(home));
        Assert.DoesNotContain((await RunAsync(home)).Gaps, g => g.Kind is ForecastGapKind.OldRecords or ForecastGapKind.DueLeftOut);

        // One that differs says what moved, all of it, and still nothing is missing after it.
        await home.RecordAsync(everyday, On(Yesterday), 9_300_00);
        Assert.Equal([("Not in your transactions, Everyday", everyday.Id, -1_600_00)], await FirstDayAsync(home));
    }

    [Fact]
    public async Task Only_the_days_after_a_recorded_balance_are_filled_in()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home, "Everyday", 20_000_00);
        await WeeklyAsync(home, everyday, -700_00, Ended, 13);
        await PayAsync(home, everyday);
        await home.RecordAsync(everyday, Day(2026, 12, 13), 12_500_00);

        // It has 1,600 more than the transactions say, with the pay of 4 December in it. Then 14 days at 700 a week, and the pay of the 18th.
        Assert.Equal([("Employer", everyday.Id, 3_000_00), ("Not in your transactions, Everyday", everyday.Id, 1_600_00), ("Usual spending since the last file", everyday.Id, -1_400_00)], await FirstDayAsync(home));
        Assert.Contains("and its balance is known to 13 December 2026. The 14 days since are filled in", Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.OldRecords).Message);
    }

    [Fact]
    public async Task An_account_that_nobody_uses_any_more_is_not_filled_in()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, old, closed) = (await OpenAsync(home, "Everyday", 20_000_00), await OpenAsync(home, "Old", 5_000_00, isSams: true), await OpenAsync(home, "Closed", 9_100_00));
        await WeeklyAsync(home, everyday, -300_00, Yesterday, 13);
        // The 92 days since then are more than the 13 weeks that are filled in at most.
        await WeeklyAsync(home, old, -200_00, new(2026, 9, 26), 13);
        await WeeklyAsync(home, closed, -700_00, Ended, 13);
        var closing = await home.AccountAsync(closed.Id);
        await home.CloseAsync(closing);

        Assert.Empty(await FirstDayAsync(home));
        var gap = Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.OldRecords);
        Assert.Equal(old.Id, gap.AccountId);
        Assert.Equal(0, gap.DaysFilled);
        Assert.Contains("too long ago to fill in", gap.Message);

        // With 91 they are filled in.
        await home.SpendAsync(old, Day(2026, 9, 27), -1);
        Assert.Contains(await FirstDayAsync(home), e => e.Label == "Usual spending since the last file" && e.Account == old.Id);
    }

    [Fact]
    public async Task A_repayment_between_two_accounts_that_end_together_is_counted_with_and_without_a_recurring_transfer()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, loan) = (await OpenAsync(home, "Everyday", 90_000_00), await OpenAsync(home, "Home loan", -300_000_00, AccountKind.Mortgage));
        await RepaidFromAsync(home, loan, everyday);
        await WeeklyAsync(home, everyday, -700_00, Ended, 13);
        // The loan shows something once a month, so it isn't old yet itself.
        await RepayAsync(home, everyday, loan, 9, 11);

        // November's interest, charged on 1 December: 6% of 296,000 for 4 nights and of 294,000 for 26, 194.63 + 1,256.55. The repayment of 5 December is what
        // clears 294,000 in 288 months at half a percent each: 1,470 / (1 - 1.005^-288).
        Assert.Equal([("Home loan", loan.Id, -1_451_18), ("Repayment, Home loan", everyday.Id, -1_928_58), ("Repayment, Home loan", loan.Id, 1_928_58), ("Usual spending since the last file", everyday.Id, -2_800_00)],
            (await FirstDayAsync(home)).OrderBy(e => e.Label).ThenBy(e => e.Cents));

        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "To the loan", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = loan.Id, AmountCents = -2_000_00, Frequency = Frequency.Monthly, FirstDue = Day(2026, 9, 5), MatchText = "Home loan",
        });
        Assert.Equal([("To the loan", everyday.Id, -2_000_00), ("To the loan", loan.Id, 2_000_00)], (await FirstDayAsync(home)).Where(e => e.Label == "To the loan").OrderBy(e => e.Cents));
        Assert.DoesNotContain(await FirstDayAsync(home), e => e.Label.StartsWith("Repayment", StringComparison.Ordinal));
    }

    /// <summary>The figures are from the version before any of this. The loan has been silent for three weeks and the savings account for four, as they are between a month's payments.</summary>
    [Fact]
    public async Task With_fresh_files_the_forecast_is_what_it_was()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, card) = (await OpenAsync(home, "Everyday", 90_000_00), await OpenAsync(home, "Card", kind: AccountKind.CreditCard));
        var (loan, savings) = (await OpenAsync(home, "Home loan", -300_000_00, AccountKind.Mortgage), await OpenAsync(home, "Savings", 5_000_00, AccountKind.Savings));
        await RepaidFromAsync(home, loan, everyday);
        await WeeklyAsync(home, everyday, -700_00, Yesterday, 13);
        await WeeklyAsync(home, card, -120_00, Yesterday, 13);
        await RepayAsync(home, everyday, loan, 9, 12);
        await home.SpendAsync(savings, Day(2026, 10, 30), 8_00, "Bonus");
        await home.SpendAsync(savings, Day(2026, 11, 30), 9_00, "Bonus");
        await home.SpendAsync(everyday, Day(2026, 12, 4), 3_000_00, "Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 18), 3_000_00, "Employer");
        await PayAsync(home, everyday);

        var run = await RunAsync(home);

        Assert.Equal([-209_643_00L, -210_111_57, -206_232_32, -204_999_41, -203_972_16], run.Points.Take(5).Select(p => p.NetWorthCents));
    }
}
