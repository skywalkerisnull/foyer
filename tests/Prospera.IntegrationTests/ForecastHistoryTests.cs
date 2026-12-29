using Google.Type;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Contract = Prospera.Contracts.V1;

namespace Prospera.IntegrationTests;

/// <summary>What a forecast takes from recent weeks besides what is entered, and what it doesn't repeat.</summary>
public class ForecastHistoryTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the last thirteen full weeks are 28 September to 27 December.</summary>
    /// <summary>The sums here are of thirteen weeks. <see cref="ForecastTrendTests"/> has the usual year.</summary>
    private static readonly (string, string) Quarter = ("Prospera:ForecastLearns", "13");

    private static readonly DateOnly Today = new(2026, 12, 28);

    private static Task<RunForecastResponse> RunAsync(Household home) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

    private static long Weekly(RunForecastResponse run, ForecastGapKind kind) => run.Gaps.Where(g => g.Kind == kind).Sum(g => g.WeeklyCents);

    private static async Task<RecurringItem> AddAsync(Household home, Account account, RecurringKind kind, long cents, string text, Date first, Frequency frequency, Account? other = null) =>
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = text, Kind = kind, AccountId = account.Id, OtherAccountId = other?.Id ?? "", AmountCents = cents, Frequency = frequency, FirstDue = first, MatchText = text,
            CategoryId = kind == RecurringKind.Transfer ? "" : (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
        });

    /// <summary>$130.00 in and $260.00 out each month, under other words, and a cent yesterday so that the weeks are whole.</summary>
    private static async Task MonthsAsync(Household home, Account account, string cameFrom)
    {
        foreach (var month in new[] { 10, 11, 12 })
        {
            await home.SpendAsync(account, Day(2026, month, 5), 130_00, cameFrom);
            await home.SpendAsync(account, Day(2026, month, 6), -260_00, "Corner store");
        }

        await home.SpendAsync(account, Day(2026, 12, 27), -1);
    }

    [Fact]
    public async Task Other_money_in_goes_on_besides_recurring_income()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 100_000_00));
        await MonthsAsync(home, joint, "From Sam");
        foreach (var month in new[] { 10, 11, 12 }) await home.SpendAsync(joint, Day(2026, month, 15), 10_00, "Board");
        await AddAsync(home, joint, RecurringKind.Income, 10_00, "Board", Day(2027, 1, 15), Frequency.Monthly);

        var run = await RunAsync(home);

        // $390.00 over 13 weeks. The board is the item's.
        var gap = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OtherIncomeFromHistory);
        Assert.Equal((30_00, "Joint"), (gap.WeeklyCents, gap.Name));
        Assert.DoesNotContain(run.Gaps, g => g.Kind == ForecastGapKind.IncomeFromHistory);
        // January has four Mondays, and the board.
        Assert.Equal(4 * 30_00 + 10_00, run.Points[2].MoneyInCents);
    }

    [Fact]
    public async Task Recurring_income_that_was_not_recognised_is_not_counted_as_other_money_too()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await MonthsAsync(home, everyday, "Some employer");
        await AddAsync(home, everyday, RecurringKind.Income, 130_00, "Other words", Day(2027, 1, 5), Frequency.Monthly);

        var run = await RunAsync(home);

        // It is said, as it could be someone else's.
        var gap = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OtherIncomeFromHistory);
        Assert.Equal(0, gap.WeeklyCents);
        Assert.StartsWith("$390.00 that came in these weeks looks like your recurring income", gap.Message);
        Assert.Equal(130_00, run.Points[2].MoneyInCents);
    }

    /// <summary>$900 a week comes from Sam, and a pay of $3,000 a fortnight begins in January. Nothing in the records is that pay.</summary>
    [Fact]
    public async Task A_pay_that_has_not_begun_takes_nothing_from_what_someone_else_pays_in()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 100_000_00));
        for (var day = new DateOnly(2026, 9, 30); day < Today; day = day.AddDays(7)) await home.SpendAsync(joint, Day(day.Year, day.Month, day.Day), 900_00, "From Sam");
        await home.SpendAsync(joint, Day(2026, 12, 27), -1);
        await AddAsync(home, joint, RecurringKind.Income, 3_000_00, "Some employer", Day(2027, 1, 8), Frequency.Fortnightly);

        Assert.Equal(900_00, Weekly(await RunAsync(home), ForecastGapKind.OtherIncomeFromHistory));
    }

    /// <summary>The account in daily use is linked to the loan. The spending stays on it, not on the one hardly used, and the page can say so.</summary>
    [Fact]
    public async Task An_everyday_account_that_becomes_an_offset_is_still_the_one_spent_from()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var used = await home.AddAsync(home.NewJointAccount(opening: 100_000_00));
        var seldom = await home.AddAsync(home.NewJointAccount(opening: 1_000_00));
        await MonthsAsync(home, used, "From Sam");
        await home.SpendAsync(seldom, Day(2026, 11, 5), -5_00, "Corner store");
        Assert.Equal(used.Id, Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.OneEverydayAccount).AccountId);

        await LoanAsync(home, used, 700_00, used);

        var run = await RunAsync(home);
        Assert.Equal(used.Id, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneEverydayAccount).AccountId);
        Assert.Equal(used.Id, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory).AccountId);
    }

    [Fact]
    public async Task A_one_off_is_said_and_not_repeated()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await home.SpendAsync(everyday, Day(2026, 3, 2), -5_00);
        await MonthsAsync(home, everyday, "From a friend");
        await home.SpendAsync(everyday, Day(2026, 11, 3), -30_000_00, "Any Motors 1234");
        await home.SpendAsync(everyday, Day(2026, 11, 2), 20_000_00, "Old car sold");

        var run = await RunAsync(home);

        Assert.Equal((60_01, 30_00), (Weekly(run, ForecastGapKind.SpendingFromHistory), Weekly(run, ForecastGapKind.IncomeFromHistory)));
        Assert.Contains("$30,000.00", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut).Message);
        Assert.Contains("$20,000.00", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffIncomeLeftOut).Message);
        Assert.All(run.Gaps, g => Assert.DoesNotContain("Motors", g.Message, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Two quarters ago is well before the weeks averaged. Under other words it is another bill, unless it was within 5% of as much.</summary>
    [Theory]
    [InlineData("Any Insurer 5678", true)]
    [InlineData("Another shop", false)]
    public async Task A_large_bill_that_was_there_before_is_no_one_off(string before, bool counts)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await home.SpendAsync(everyday, Day(2026, 5, 4), -2_400_00, before);
        await home.SpendAsync(everyday, Day(2026, 11, 4), -2_600_00, "Any Insurer 1234");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        // Two in 184 days: $2,600.00 every 184 days is $98.91 a week.
        Assert.Equal(counts ? 98_92 : 1, Weekly(run, ForecastGapKind.SpendingFromHistory));
        Assert.Equal(!counts, run.Gaps.Any(g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut));
    }

    [Fact]
    public async Task Records_that_begin_lately_call_nothing_a_one_off()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await home.SpendAsync(everyday, Day(2026, 9, 28), -2_600_00, "Any Insurer 1234");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var gap = Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal(200_01, gap.WeeklyCents);
        Assert.Contains("One payment of $2,600.00 in it is far bigger than the rest", gap.Message);
    }

    [Fact]
    public async Task A_pair_that_can_only_be_a_transfer_is_one_on_both_sides()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, joint) = (await home.AddAsync(opening: 100_000_00), await home.AddAsync(home.NewJointAccount(opening: 1_000_00)));
        await home.SpendAsync(everyday, Day(2026, 9, 28), -13_00);
        await home.SpendAsync(everyday, Day(2026, 11, 3), -1_300_00, "To joint");
        await home.SpendAsync(joint, Day(2026, 11, 4), 1_300_00, "From Alex");
        foreach (var account in new[] { everyday, joint }) await home.SpendAsync(account, Day(2026, 12, 27), -13_00);

        var run = await RunAsync(home);

        Assert.Equal((3_00, 100_00, 0), (Weekly(run, ForecastGapKind.SpendingFromHistory), Weekly(run, ForecastGapKind.TransfersFromHistory), Weekly(run, ForecastGapKind.IncomeFromHistory)));
        Assert.Equal(0, run.Points.Sum(p => p.MoneyInCents));
    }

    /// <summary>The terms repay $700 from the everyday account. The rent account's $300 is paid besides that, or goes towards it when nothing else does.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_second_repayment_from_another_account_is_paid_besides_the_terms(bool hasOwn)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, rent) = (await home.AddAsync(opening: 100_000_00), await home.AddAsync(opening: 100_000_00));
        var request = home.NewAccount(AccountKind.Mortgage, -300_000_00);
        request.Source = BalanceSource.Transactions;
        var loan = await home.AddAsync(request);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new Contract.RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = Contract.RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1),
                RepaymentFrequency = Frequency.Weekly, FirstRepayment = Day(2026, 12, 31), SetRepaymentCents = 700_00, PaidFromAccountId = everyday.Id, ChargeDay = 1,
            },
        });
        var own = hasOwn ? await AddAsync(home, everyday, RecurringKind.Transfer, -700_00, "Loan", Day(2026, 12, 31), Frequency.Weekly, loan) : null;
        var extra = await AddAsync(home, rent, RecurringKind.Transfer, -300_00, "Rent to loan", Day(2027, 1, 1), Frequency.Weekly, loan);

        var run = await RunAsync(home);

        var left = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.RepaidByTerms);
        Assert.Equal((hasOwn ? own! : extra).Id, left.ItemId);
        var at = run.Accounts.Select(a => a.Id).ToList();
        // January has four Thursdays from the 7th and one on 31 December before it, and five Fridays.
        Assert.Equal((hasOwn ? -4 * 700_00 : (5 * 300_00) - (4 * 700_00), -5 * 300_00), (Change(everyday), Change(rent)));
        Assert.Equal(hasOwn ? 300_00 : 0, Weekly(run, ForecastGapKind.PaidBesidesTerms));

        long Change(Account account) => run.Points[2].BalancesCents[at.IndexOf(account.Id)] - run.Points[1].BalancesCents[at.IndexOf(account.Id)];
    }

    private static async Task<Account> LoanAsync(Household home, Account paidFrom, long set, params Account[] offsets)
    {
        var request = home.NewAccount(AccountKind.Mortgage, -300_000_00);
        request.Source = BalanceSource.Transactions;
        var loan = await home.AddAsync(request);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new Contract.RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = Contract.RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1),
                RepaymentFrequency = Frequency.Weekly, FirstRepayment = Day(2026, 12, 31), SetRepaymentCents = set, PaidFromAccountId = paidFrom.Id, ChargeDay = 1, OffsetAccountIds = { offsets.Select(o => o.Id) },
            },
        });
        return loan;
    }

    private static async Task MoveAsync(Household home, Account from, Account to, Date on, long cents, string words)
    {
        await home.SpendAsync(from, on, -cents, words);
        await home.SpendAsync(to, on, cents, words);
    }

    /// <summary>One day in each of the thirteen weeks, counted from its Monday.</summary>
    private static IEnumerable<Date> Weeks(int day) => Enumerable.Range(0, 13).Select(w => new DateOnly(2026, 9, 28).AddDays((7 * w) + day)).Select(d => Day(d.Year, d.Month, d.Day));

    [Fact]
    public async Task What_is_moved_by_hand_goes_on_besides_a_recurring_transfer()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, joint) = (await home.AddAsync(opening: 100_000_00), await home.AddAsync(home.NewJointAccount(opening: 1_000_00)));
        foreach (var on in Weeks(1)) await MoveAsync(home, everyday, joint, on, 100_00, "Weekly share");
        foreach (var on in Weeks(3)) await MoveAsync(home, everyday, joint, on, 900_00, "By hand");
        foreach (var account in new[] { everyday, joint }) await home.SpendAsync(account, Day(2026, 12, 27), -13_00);
        await AddAsync(home, everyday, RecurringKind.Transfer, -100_00, "Weekly share", Day(2026, 12, 29), Frequency.Weekly, joint);

        var run = await RunAsync(home);

        Assert.Equal(900_00, Weekly(run, ForecastGapKind.TransfersFromHistory));
        Assert.Contains("besides the recurring ones", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory).Message);
    }

    [Theory]
    [InlineData(700_00, 0)]       // two halves of the set repayment
    [InlineData(500_00, 200_00)]  // $200 a week above it
    public async Task Two_transfers_that_make_up_one_repayment_are_paid_once(long set, long besides)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        var loan = await LoanAsync(home, everyday, set);
        await AddAsync(home, everyday, RecurringKind.Transfer, -350_00, "Half", Day(2026, 12, 31), Frequency.Weekly, loan);
        await AddAsync(home, everyday, RecurringKind.Transfer, -350_00, "Other half", Day(2026, 12, 31), Frequency.Weekly, loan);

        var run = await RunAsync(home);

        Assert.Equal(besides, Weekly(run, ForecastGapKind.PaidBesidesTerms));
        // Four Thursdays in January at $700 in all.
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(everyday.Id);
        Assert.Equal(-4 * 700_00, run.Points[2].BalancesCents[at] - run.Points[1].BalancesCents[at]);
    }

    [Fact]
    public async Task Money_from_outside_into_savings_and_a_repayment_that_is_not_recurring_are_told()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await home.AddAsync(opening: 100_000_00), await home.AddAsync(AccountKind.Savings, 100_00));
        var loan = await LoanAsync(home, everyday, 700_00);
        foreach (var on in Weeks(3)) await MoveAsync(home, everyday, loan, on, 700_00, "Repayment");
        await MoveAsync(home, everyday, loan, Day(2026, 11, 10), 2_600_00, "Extra");
        await home.SpendAsync(savings, Day(2026, 11, 11), 1_300_00, "From Sam");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -13_00);

        var run = await RunAsync(home);

        Assert.Equal(100_00, Weekly(run, ForecastGapKind.OutsideMoneyLeftOut));
        // $2,600 less the $700 of a repayment due just outside the weeks, which may have been made in them.
        Assert.Equal(146_15, Weekly(run, ForecastGapKind.RepaymentLeftOut));
    }

    /// <summary>
    /// Alex and Sam, by the week. In from outside: Alex's pay of $2,600 a fortnight, $1,300, and $650 that Sam sends from an account that isn't here: $1,950.
    /// Out: $400 of groceries on the joint card and the yearly insurance of $2,600, $50: $450. The loan takes $1,050, in two transfers of $750 and $300.
    /// Between: Alex sends the joint account $100 that recurs and $900 by hand, and two equal moves from the offset are $1,000, $76.93.
    /// </summary>
    [Fact]
    public async Task A_whole_household_comes_to_what_its_weeks_do()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var alexs = await home.AddAsync(opening: 100_000_00);
        var opened = home.NewJointAccount(opening: 50_000_00);
        opened.OpeningDate = Day(2025, 1, 1);
        var joint = await home.AddAsync(opened);
        var card = await home.AddAsync(home.NewJointAccount(AccountKind.CreditCard));
        var offset = await home.AddAsync(home.NewJointAccount(AccountKind.Offset, 20_000_00));
        var loan = await LoanAsync(home, joint, 1_050_00, offset);
        await home.SpendAsync(joint, Day(2025, 11, 4), -2_600_00, "Any Insurer 1111");
        await home.SpendAsync(joint, Day(2026, 11, 3), -2_600_00, "Any Insurer 2222");
        await home.SpendAsync(joint, Day(2026, 10, 20), -20_000_00, "Any Motors");
        for (var pay = 0; pay < 7; pay++) await home.SpendAsync(alexs, Pay(pay), 2_600_00, pay == 3 ? "Salary adjusted" : "Any Employer");
        foreach (var on in Weeks(1)) await MoveAsync(home, alexs, joint, on, 100_00, "Weekly share");
        foreach (var on in Weeks(3)) await MoveAsync(home, alexs, joint, on, 900_00, "By hand");
        foreach (var on in Weeks(2)) await home.SpendAsync(joint, on, 650_00, "From Sam");
        foreach (var on in Weeks(4))
        {
            await home.SpendAsync(card, on, -400_00, "Groceries");
            await MoveAsync(home, joint, card, on, 400_00, "Card payment");
            await MoveAsync(home, joint, loan, on, 750_00, "Loan one");
            await MoveAsync(home, joint, loan, on, 300_00, "Loan two");
        }

        foreach (var _ in new[] { 1, 2 }) await MoveAsync(home, offset, joint, Day(2026, 11, 14), 500_00, "Top up");
        foreach (var account in new[] { alexs, joint }) await home.SpendAsync(account, Day(2026, 12, 27), 1);
        await AddAsync(home, alexs, RecurringKind.Income, 2_600_00, "Any Employer", Day(2027, 1, 8), Frequency.Fortnightly);
        await AddAsync(home, alexs, RecurringKind.Transfer, -100_00, "Weekly share", Day(2026, 12, 29), Frequency.Weekly, joint);
        await AddAsync(home, joint, RecurringKind.Transfer, -750_00, "Loan one", Day(2027, 1, 1), Frequency.Weekly, loan);
        await AddAsync(home, joint, RecurringKind.Transfer, -300_00, "Loan two", Day(2027, 1, 1), Frequency.Weekly, loan);

        var run = await RunAsync(home);

        Assert.Equal((650_00, 0L), (Weekly(run, ForecastGapKind.IncomeFromHistory), Weekly(run, ForecastGapKind.OtherIncomeFromHistory)));
        Assert.Equal(450_00, Weekly(run, ForecastGapKind.SpendingFromHistory));
        Assert.Equal(900_00 + 76_93, Weekly(run, ForecastGapKind.TransfersFromHistory));
        Assert.Equal(0, Weekly(run, ForecastGapKind.PaidBesidesTerms));
        Assert.Contains("$20,000.00", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut).Message);
        // January: two pays and four Mondays of Sam's.
        Assert.Equal((2 * 2_600_00) + (4 * 650_00), run.Points[2].MoneyInCents);

        static Date Pay(int number) => new DateOnly(2026, 10, 2).AddDays(14 * number) is var on ? Day(on.Year, on.Month, on.Day) : throw new InvalidOperationException();
    }
}
