using Prospera.DemoData;

namespace Prospera.UnitTests.DemoData;

public sealed class VanMoneyTests
{
    [Theory]
    [InlineData(2025, 12)]
    [InlineData(2026, 7)]
    public void The_van_pays_its_way_and_leaves_nothing(int year, int month)
    {
        var van = VanMoney.From(new(year, month, 1));

        Assert.All(van.Rows, r => Assert.InRange(r.Date, van.Start, van.ClosedOn));
        foreach (var account in VanMoney.All)
        {
            Assert.Equal(0, van.BalanceOn(account, van.ClosedOn));
            for (var day = van.Start; day <= van.ClosedOn; day = day.AddDays(1))
            {
                if (account == VanMoney.Loan) Assert.True(van.BalanceOn(account, day) <= 0);
                else Assert.True(van.BalanceOn(account, day) >= 0, $"{account.Name} is short on {day:yyyy-MM-dd}.");
            }
        }

        Assert.All(van.Rows.Where(r => r.Transfer > 0).GroupBy(r => r.Transfer), pair => Assert.Equal((2, 0), (pair.Count(), pair.Sum(r => r.Cents))));
        // Prospera refuses two rows it can't tell apart in one file.
        Assert.Equal(van.Rows.Count, van.Rows.Select(r => (r.Account, r.Date, r.Cents, r.Description)).Distinct().Count());
    }
}
