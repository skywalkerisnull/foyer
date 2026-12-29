using Prospera.Contracts.V1;
using Foyer.Tests;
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
    [Theory, Setting("prospera.forecast_learns")]
    [InlineData(null)]
    [InlineData("13")]
    [InlineData("104")]
    public async Task Savings_that_grow_go_on_growing_after_a_large_withdrawal(string? weeks)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: weeks is null ? null : ("Prospera:ForecastLearns", weeks));
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 50_000_00);
        var savings = await home.AddAsync(AccountKind.Savings, opening: 20_000_00);
        for (var on = new DateOnly(2026, 1, 9); on < Today; on = on.AddDays(14)) await MoveAsync(home, everyday, savings, on, 100_00);
        await MoveAsync(home, savings, everyday, new(2026, 11, 30), 3_000_00);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);

        var run = await RunAsync(home);

        var balances = BalancesOf(run, savings);
        Assert.All(balances.Zip(balances.Skip(1)), b => Assert.True(b.Second >= b.First, $"{b.Second} after {b.First}"));
        // 26 fortnights of $100, give or take one at either end.
        Assert.InRange(balances[^1] - balances[0], 2_300_00, 2_800_00);
        var said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.OneOffTransferLeftOut);
        Assert.Contains("$3,000.00", said.Message);
        Assert.Equal(everyday.Id, said.AccountId);
    }

    /// <summary>A pay that rose in September is recurring at what it is now, so the months before aren't other money besides it.</summary>
    [Fact]
    public async Task A_pay_from_before_a_rise_is_not_other_money()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 10_000_00);
        for (var month = 1; month <= 12; month++) await home.SpendAsync(everyday, Day(2026, month, 15), month < 9 ? 5_000_00 : 5_600_00, "Any Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Pay", Kind = RecurringKind.Income, AccountId = everyday.Id, AmountCents = 5_600_00, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 15), MatchText = "Any Employer",
            CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
        });

        Assert.DoesNotContain((await RunAsync(home)).Gaps, g => g.Kind is ForecastGapKind.OtherIncomeFromHistory);
    }
}
