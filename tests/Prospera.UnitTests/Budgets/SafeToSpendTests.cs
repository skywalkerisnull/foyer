using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>Expected values are printed by docs/superpowers/plans/2026-12-26-budget-figures.py or worked out by hand.</summary>
public class SafeToSpendTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);
    private static readonly DateOnly Pay = new(2026, 12, 31);

    /// <summary>The joint budget's schedule in the spec's example.</summary>
    private static readonly (DateOnly, long)[] Schedule =
    [
        (new(2026, 12, 28), -36800), (Pay, 230000), (new(2027, 1, 1), -323600), (new(2027, 1, 12), -8900), (new(2027, 1, 14), -215000), (new(2027, 1, 14), 230000),
        (new(2027, 1, 15), 420000), (new(2027, 1, 28), -36800), (new(2027, 1, 28), 230000),
    ];

    private static SafeToSpendResult Example() => SafeToSpend.Calculate(357546, Today, Pay, Schedule, [28000, 9000], [(156892, 223900), (80000, 0)]);

    [Fact]
    public void The_worked_example()
    {
        var result = Example();

        Assert.Equal((64246, 357546, 144246, new DateOnly(2027, 1, 13), 80000, Pay), (result.SafeCents, result.CashCents, result.LowPointCents, result.LowPointOn, result.HeldCents, result.NextPay));
    }

    // Two pays or a pay and a bill on one day count together.
    [Theory]
    [InlineData("2026-12-25", 357546)]
    [InlineData("2026-12-28", 320746)]
    [InlineData("2026-12-31", 545461)]
    [InlineData("2027-01-01", 216575)]
    [InlineData("2027-01-13", 144246)]
    [InlineData("2027-01-14", 153961)]
    [InlineData("2027-01-15", 568675)]
    [InlineData("2027-01-28", 693161)]
    public void What_the_accounts_would_hold(string day, long expected) => Assert.Equal(expected, Example().Days.Single(d => d.Date == DateOnly.Parse(day)).Cents);

    [Fact]
    public void It_looks_at_35_days()
    {
        var days = Example().Days;

        Assert.Equal((35, Today, new DateOnly(2027, 1, 28)), (days.Count, days[0].Date, days[^1].Date));
        Assert.Equal(1000, SafeToSpend.Calculate(1000, Today, Pay, [(new(2027, 1, 29), -500)], [], []).SafeCents);
        Assert.Equal(500, SafeToSpend.Calculate(1000, Today, Pay, [(new(2027, 1, 28), -500)], [], []).SafeCents);
    }

    [Fact]
    public void Without_a_pay_the_next_is_taken_to_be_in_a_week()
    {
        var result = SafeToSpend.Calculate(100000, Today, null, [], [7000], []);

        // 1 January is a Friday. From then to 28 January is 28 days of 1000.
        Assert.Equal(new DateOnly(2027, 1, 1), result.NextPay);
        Assert.Equal((100000, 99000), (result.Days[6].Cents, result.Days[7].Cents));
        Assert.Equal((72000, new DateOnly(2027, 1, 28)), (result.LowPointCents, result.LowPointOn));
    }

    [Fact]
    public void What_is_late_or_due_today_counts_today()
    {
        var result = SafeToSpend.Calculate(10000, Today, Pay, [(new(2026, 12, 15), -3000), (Today, -2000)], [], []);

        Assert.Equal((5000, 5000, Today), (result.Days[0].Cents, result.LowPointCents, result.LowPointOn));
    }

    [Theory]
    [InlineData(300000, 223900, 76100)]
    [InlineData(156892, 223900, 0)]
    [InlineData(-5000, 0, 0)]
    public void Held_is_what_a_set_aside_envelope_has_beyond_its_bills(long left, long due, long held) =>
        Assert.Equal(held, SafeToSpend.Calculate(1000000, Today, Pay, [], [], [(left, due)]).HeldCents);

    [Fact]
    public void Being_short_is_negative()
    {
        var result = SafeToSpend.Calculate(-10000, Today, Pay, [(new(2027, 1, 5), -5000)], [], [(2000, 0)]);

        Assert.Equal((-17000, -15000, new DateOnly(2027, 1, 5)), (result.SafeCents, result.LowPointCents, result.LowPointOn));
    }
}
