using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

public sealed class AccountCoverTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    [Fact]
    public void The_designs_example_comes_out_to_the_cent()
    {
        var shortage = AccountCover.Of(1_793_80, Today, 35, [Due("Top-up", 1, 15, 1_900_00), Due("Home insurance", 1, 14, -1_767_01), Due("Energy", 1, 5, -391_20), Due("Rates", 1, 20, -900_00)])!;

        // 1,793.80 - 391.20 = 1,402.60, less 1,767.01.
        Assert.Equal((364_41, new DateOnly(2027, 1, 14), new DateOnly(2027, 1, 14)), (shortage.ShortCents, shortage.ShortFrom, shortage.LowestOn));
        Assert.Equal(["Energy", "Home insurance"], shortage.Counted.Select(d => d.Name));
        Assert.Equal("Top-up", shortage.NextTopUp!.Name);
        Assert.Null(AccountCover.Of(1_793_80 + 364_41, Today, 35, [Due("Home insurance", 1, 14, -1_767_01), Due("Energy", 1, 5, -391_20)]));
    }

    [Fact]
    public void A_top_up_that_is_late_or_on_its_way_is_not_counted_and_a_late_bill_goes_out_today()
    {
        var late = Due("Top-up", 12, 20, 500_00) with { Late = true };
        var sent = Due("Extra", 12, 25, 100_00) with { OtherHasIt = true };
        var bill = Due("Water", 12, 18, -300_00) with { Late = true };

        var shortage = AccountCover.Of(250_00, Today, 35, [late, sent, bill])!;

        Assert.Equal((50_00, Today, null), (shortage.ShortCents, shortage.ShortFrom, shortage.NextTopUp));
        Assert.Equal(["Top-up", "Extra"], shortage.Awaited.Select(d => d.Name));
    }

    [Fact]
    public void Money_due_in_today_counts_from_tomorrow()
    {
        Assert.Equal(20_00, AccountCover.Of(80_00, Today, 35, [Due("Top-up", 12, 25, 500_00), Due("Water", 12, 25, -100_00)])!.ShortCents);
        Assert.Null(AccountCover.Of(80_00, Today, 35, [Due("Top-up", 12, 25, 500_00), Due("Water", 12, 26, -100_00)]));
    }

    [Fact]
    public void An_overdrawn_account_with_nothing_due_says_nothing() => Assert.Null(AccountCover.Of(-10_00, Today, 35, [Due("Top-up", 1, 2, 5_00), Due("Water", 1, 9, -100_00)]));

    [Fact]
    public void It_is_what_a_walk_day_by_day_comes_to()
    {
        var random = new Random(20261227);
        for (var household = 0; household < 2_000; household++)
        {
            var balance = random.Next(-200, 2_000) * 100L;
            var dues = Enumerable.Range(0, random.Next(0, 8)).Select(i => new AccountDue(Guid.NewGuid(), $"Item {i}", Today.AddDays(random.Next(-14, 50)), random.Next(1, 900) * (random.Next(4) == 0 ? 100L : -100L)))
                .Select(d => d with { Late = d.Due < Today }).ToList();

            // By hand: a purse, one day at a time, until money comes in or five weeks are up.
            long purse = balance, lowest = 0;
            for (var day = Today; day < Today.AddDays(35); day = day.AddDays(1))
            {
                var into = dues.Where(d => d.Cents > 0 && !d.Late && (d.Due == day && day > Today || (d.Due == Today && day == Today.AddDays(1)))).Sum(d => d.Cents);
                var outOf = dues.Where(d => d.Cents < 0 && (d.Due == day || (day == Today && d.Due < Today))).Sum(d => d.Cents);
                purse += into + outOf;
                if (outOf < 0) lowest = Math.Min(lowest, purse);
                if (into > 0) break;
            }

            var shortage = AccountCover.Of(balance, Today, 35, dues);
            Assert.Equal(-lowest, shortage?.ShortCents ?? 0);
            if (shortage is not null) Assert.Equal(-shortage.ShortCents, balance + shortage.Counted.Sum(d => d.Cents));
        }
    }

    private static AccountDue Due(string name, int month, int day, long cents) => new(Guid.NewGuid(), name, new(month == 12 ? 2026 : 2027, month, day), cents);
}
