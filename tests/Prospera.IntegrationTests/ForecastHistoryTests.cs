using Google.Type;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;
using Contract = Prospera.Contracts.V1;

namespace Prospera.IntegrationTests;

/// <summary>What a forecast takes from recent weeks besides what is entered, and what it doesn't repeat.</summary>
public class ForecastHistoryTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the last thirteen full weeks are 28 September to 27 December.</summary>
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
        await using var host = fixture.OnNewDatabase(Today);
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
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await MonthsAsync(home, everyday, "Some employer");
        await AddAsync(home, everyday, RecurringKind.Income, 130_00, "Other words", Day(2027, 1, 5), Frequency.Monthly);

        var run = await RunAsync(home);

        Assert.DoesNotContain(run.Gaps, g => g.Kind == ForecastGapKind.OtherIncomeFromHistory);
        Assert.Equal(130_00, run.Points[2].MoneyInCents);
    }

    [Fact]
    public async Task A_one_off_is_said_and_not_repeated()
    {
        await using var host = fixture.OnNewDatabase(Today);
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

    /// <summary>Two quarters ago is well before the weeks averaged.</summary>
    [Theory]
    [InlineData("Any Insurer 5678", true)]
    [InlineData("Another shop", false)]
    public async Task A_large_bill_that_was_there_before_is_no_one_off(string before, bool counts)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await home.SpendAsync(everyday, Day(2026, 5, 4), -2_500_00, before);
        await home.SpendAsync(everyday, Day(2026, 11, 4), -2_600_00, "Any Insurer 1234");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        Assert.Equal(counts ? 200_01 : 1, Weekly(run, ForecastGapKind.SpendingFromHistory));
        Assert.Equal(!counts, run.Gaps.Any(g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut));
    }

    [Fact]
    public async Task Records_that_begin_lately_call_nothing_a_one_off()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 100_000_00);
        await home.SpendAsync(everyday, Day(2026, 9, 28), -2_600_00, "Any Insurer 1234");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        Assert.Equal(200_01, Weekly(await RunAsync(home), ForecastGapKind.SpendingFromHistory));
    }

    [Fact]
    public async Task A_pair_that_can_only_be_a_transfer_is_one_on_both_sides()
    {
        await using var host = fixture.OnNewDatabase(Today);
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

    /// <summary>The terms repay it from the everyday account. The rent account's own weekly transfer goes on as well.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_second_repayment_from_another_account_is_paid_besides_the_terms(bool hasOwn)
    {
        await using var host = fixture.OnNewDatabase(Today);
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
        Assert.Equal((-4 * 700_00, hasOwn ? -5 * 300_00 : 0), (Change(everyday), Change(rent)));

        long Change(Account account) => run.Points[2].BalancesCents[at.IndexOf(account.Id)] - run.Points[1].BalancesCents[at.IndexOf(account.Id)];
    }
}
