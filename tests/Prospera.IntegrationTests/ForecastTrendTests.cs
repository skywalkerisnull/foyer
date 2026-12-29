using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What a forecast makes of a year of someone's records. Each test has its own database, because a forecast is of everything in it.</summary>
public class ForecastTrendTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static Task<RunForecastResponse> RunAsync(Household home) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

    private static long[] BalancesOf(RunForecastResponse run, Account account)
    {
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(account.Id);
        return [.. run.Points.Select(p => p.BalancesCents[at])];
    }

    private static async Task MoveAsync(Household home, Account from, Account to, DateOnly on, long cents)
    {
        var day = Day(on.Year, on.Month, on.Day);
        var (left, arrived) = (await home.SpendAsync(from, day, -cents, "Moved"), await home.SpendAsync(to, day, cents, "Moved"));
        // Prospera may have linked them by itself.
        if ((await home.GetAsync<Transaction>($"/prospera/v1/transactions/{left.Id}")).TransferTransactionId.Length > 0) return;
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
    }

    /// <summary>$100 saved each fortnight for a year, and $3,000 taken out four weeks ago for a holiday.</summary>
    [Fact]
    public async Task Savings_that_grow_go_on_growing_after_a_large_withdrawal()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 50_000_00);
        var savings = await home.AddAsync(AccountKind.Savings, opening: 20_000_00);
        for (var on = new DateOnly(2026, 1, 9); on < Today; on = on.AddDays(14)) await MoveAsync(home, everyday, savings, on, 100_00);
        await MoveAsync(home, savings, everyday, new(2026, 11, 30), 3_000_00);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        var balances = BalancesOf(run, savings);
        Assert.All(balances.Zip(balances.Skip(1)), b => Assert.True(b.Second >= b.First, $"{b.Second} after {b.First}"));
        // Six or seven fortnights fall in the 13 weeks, and the year has 52 or 53 of the weeks they are averaged over.
        Assert.InRange(balances[^1] - balances[0], 2_300_00, 2_860_00);
        var said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffTransferLeftOut);
        Assert.Contains("$3,000.00", said.Message);
        Assert.Equal(everyday.Id, said.AccountId);
    }

    /// <summary>$200 saved each fortnight for two years, and about $1,250 taken out five times, twice of those lately. Over the last year $5,200 went in and $4,900 came out.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Savings_that_grow_go_on_growing_when_two_large_withdrawals_came_lately(bool linked)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenedAsync(AccountKind.Transaction, 50_000_00), await OpenedAsync(linked ? AccountKind.Transaction : AccountKind.Savings, 20_000_00));
        // An everyday account that is a loan's offset is still no savings account, so what leaves it isn't called withdrawals.
        if (linked) await LinkAsync(savings);
        for (var on = new DateOnly(2025, 1, 7); on < Today; on = on.AddDays(14)) await MoveAsync(home, everyday, savings, on, 200_00);
        foreach (var (weeks, cents) in new[] { (61, 1_300_00L), (47, 1_200_00L), (24, 1_300_00L), (12, 1_150_00L), (5, 1_250_00L) }) await MoveAsync(home, savings, everyday, Today.AddDays(-7 * weeks), cents);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        var balances = BalancesOf(run, savings);
        // $200 a fortnight less $94.23 a week, and seven of the fortnights fall in the 13 weeks. It was $4,000 a year less.
        Assert.InRange(balances[^1] - balances[0], 400_00, 1_000_00);
        Assert.DoesNotContain(run.Gaps, g => g.Kind == ForecastGapKind.OneOffTransferLeftOut);
        Assert.Contains($"are the average of these weeks, except that large {(linked ? "transfers" : "withdrawals")} are counted as often as they came in the last year.", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory).Message);

        Task<Account> OpenedAsync(AccountKind kind, long opening)
        {
            var request = home.NewAccount(kind, opening);
            request.OpeningDate = Day(2025, 1, 1);
            return home.AddAsync(request);
        }

        // It is out of the budget, as a savings account is.
        async Task LinkAsync(Account account)
        {
            await home.PutAsync<SetBudgetAccountResponse>($"/prospera/v1/budgets/accounts/{account.Id}", new SetBudgetAccountRequest { InBudget = false });
            var request = home.NewAccount(AccountKind.Mortgage, -300_000_00);
            request.Source = BalanceSource.Transactions;
            var loan = await home.AddAsync(request);
            await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
            {
                Loan = new()
                {
                    Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2050, 1, 1), RepaymentFrequency = Frequency.Monthly,
                    FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id, OffsetPeriods = new() { Periods = { new OffsetPeriod { AccountId = account.Id, From = Day(2026, 12, 1) } } },
                },
            });
        }
    }

    /// <summary>$2,000 a month is recurring, so a year of it doesn't make $5,000 that moved once a habit.</summary>
    [Fact]
    public async Task A_recurring_transfers_past_does_not_make_a_one_off_a_habit()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 90_000_00);
        var savings = await home.AddAsync(AccountKind.Savings, opening: 1_000_00);
        for (var month = 1; month <= 12; month++) await MoveAsync(home, everyday, savings, new(2026, month, 5), 2_000_00);
        await MoveAsync(home, everyday, savings, new(2026, 11, 18), 5_000_00);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Saving", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = savings.Id, AmountCents = -2_000_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 5), MatchText = "Moved",
        });
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffTransferLeftOut);
        Assert.DoesNotContain(run.Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory);
        Assert.Equal(12 * 2_000_00, BalancesOf(run, savings) is var balances ? balances[^1] - balances[0] : 0);
    }

    /// <summary>$5,000 paid off a loan without terms, once. Both sides have it, so nothing is gained from nowhere. The loan is large enough not to be cleared in the year.</summary>
    [Fact]
    public async Task A_one_off_to_a_loan_without_terms_is_on_both_sides_or_neither()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 90_000_00);
        var request = home.NewAccount(AccountKind.CarLoan, -60_000_00);
        request.Source = BalanceSource.Transactions;
        var loan = await home.AddAsync(request);
        for (var on = new DateOnly(2026, 1, 9); on < Today; on = on.AddDays(14)) await MoveAsync(home, everyday, loan, on, 100_00);
        await MoveAsync(home, everyday, loan, new(2026, 11, 30), 5_000_00);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        var (cash, owed) = (BalancesOf(run, everyday), BalancesOf(run, loan));
        // To the cent a week that averages are rounded by, and the cent of spending.
        Assert.InRange(Math.Abs(cash[^1] - cash[0] + owed[^1] - owed[0]), 0, 2_00);
    }
}
