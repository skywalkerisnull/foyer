using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>Expected values are printed by docs/prospera/superpowers/plans/2026-12-26-budget-figures.py or worked out by hand.</summary>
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

    private static SafeToSpendResult Example() => SafeToSpend.Calculate(357546, Today, 35, Pay, Schedule, [Reserve(28000), Reserve(9000)], [(156892, 223900), (80000, 0)]);

    private static SpendingReserve Reserve(long weekly, params (DateOnly, long)[] bills) => new((from, to) => BudgetCalendar.PartsBetween(weekly, from, to, DateOnly.MinValue), bills);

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
        Assert.Equal(1000, SafeToSpend.Calculate(1000, Today, 35, Pay, [(new(2027, 1, 29), -500)], [], []).SafeCents);
        Assert.Equal(500, SafeToSpend.Calculate(1000, Today, 35, Pay, [(new(2027, 1, 28), -500)], [], []).SafeCents);
    }

    /// <summary>The example with Internet taken out of the schedule, to be paid from Eating out.</summary>
    private static SafeToSpendResult WithBill(DateOnly due, long cents) =>
        SafeToSpend.Calculate(357546, Today, 35, Pay, [.. Schedule.Where(s => s.Item2 != -8900)], [Reserve(28000), Reserve(9000, (due, cents))], [(156892, 215000), (80000, 0)]);

    [Fact]
    public void A_spending_envelope_pays_its_bill_from_what_is_reserved()
    {
        var result = WithBill(new(2027, 1, 12), 8900);

        Assert.Equal((73146, 153146, new DateOnly(2027, 1, 13)), (result.SafeCents, result.LowPointCents, result.LowPointOn));
    }

    [Fact]
    public void A_bill_larger_than_what_is_reserved_so_far_counts_instead()
    {
        // By 1 January Eating out has 2571. By the 13th it has 18000, against the bill of 50000.
        Assert.Equal(210246, WithBill(new(2027, 1, 1), 8900).Days.Single(d => d.Date == new DateOnly(2027, 1, 1)).Cents);
        Assert.Equal((121146, 41146), WithBill(new(2027, 1, 12), 50000) is var r ? (r.LowPointCents, r.SafeCents) : default);
    }

    [Fact]
    public void A_spending_envelopes_bill_before_the_pay_comes_off_as_well()
    {
        var result = SafeToSpend.Calculate(100000, Today, 35, Pay, [], [Reserve(7000, (new(2026, 12, 20), 500), (new(2026, 12, 30), 300))], []);

        // Late today; then the 30th; then a day's 1000 from the 31st.
        Assert.Equal((99500, 99200, 98200), (result.Days[0].Cents, result.Days[5].Cents, result.Days[6].Cents));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2027-01-29")]
    [InlineData("2026-12-25")]
    public void Without_a_pay_in_these_days_envelopes_are_reserved_from_tomorrow(string? pay)
    {
        var result = SafeToSpend.Calculate(
            357546, Today, 35, pay is null ? null : DateOnly.Parse(pay), [(new(2026, 12, 28), -36800), (new(2027, 1, 28), -36800)], [Reserve(28000), Reserve(9000)], [(80000, 0)]);

        Assert.Equal((null, new DateOnly(2026, 12, 26)), (result.NextPay, result.ReservedFrom));
        Assert.Equal((24232, 104232, new DateOnly(2027, 1, 28)), (result.SafeCents, result.LowPointCents, result.LowPointOn));
    }

    [Fact]
    public void A_pay_on_the_last_day_is_known() =>
        Assert.Equal(new DateOnly(2027, 1, 28), SafeToSpend.Calculate(0, Today, 35, new(2027, 1, 28), [], [], []).NextPay);

    [Fact]
    public void What_is_late_or_due_today_counts_today()
    {
        var result = SafeToSpend.Calculate(10000, Today, 35, Pay, [(new(2026, 12, 15), -3000), (Today, -2000)], [], []);

        Assert.Equal((5000, 5000, Today), (result.Days[0].Cents, result.LowPointCents, result.LowPointOn));
    }

    [Theory]
    [InlineData(300000, 223900, 76100)]
    [InlineData(156892, 223900, 0)]
    [InlineData(-5000, 0, 0)]
    public void Held_is_what_a_set_aside_envelope_has_beyond_its_bills(long left, long due, long held) =>
        Assert.Equal(held, SafeToSpend.Calculate(1000000, Today, 35, Pay, [], [], [(left, due)]).HeldCents);

    [Fact]
    public void Being_short_is_negative()
    {
        var result = SafeToSpend.Calculate(-10000, Today, 35, Pay, [(new(2027, 1, 5), -5000)], [], [(2000, 0)]);

        Assert.Equal((-17000, -15000, new DateOnly(2027, 1, 5)), (result.SafeCents, result.LowPointCents, result.LowPointOn));
    }
}
