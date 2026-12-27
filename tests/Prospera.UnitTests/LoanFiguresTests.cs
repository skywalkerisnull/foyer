using Prospera.Server.Web;

namespace Prospera.UnitTests;

public sealed class LoanFiguresTests
{
    [Theory]
    // $300,000 owed, $20,000 and $5,000.50 in offset.
    [InlineData(30_000_000, new long[] { 2_000_000, 500_050 }, 27_499_950)]
    // An overdrawn offset takes nothing off, and adds nothing.
    [InlineData(30_000_000, new long[] { -1_000 }, 30_000_000)]
    // More in offset than is owed: nothing is charged.
    [InlineData(1_000, new long[] { 5_000 }, 0)]
    public void Interest_is_charged_on_what_the_offsets_do_not_cover(long owed, long[] offsets, long on) =>
        Assert.Equal(on, LoanFigures.InterestOn(owed, offsets));

    private static (DateOnly, long)[] Points(params long[] balances) => [.. balances.Select((b, i) => (new DateOnly(2027, 1, 31).AddMonths(i), b))];

    [Fact]
    public void A_loan_is_paid_off_at_the_first_point_after_the_last_that_owes() =>
        // Redrawn in between: only the last time it is cleared counts.
        Assert.Equal((LoanPayoffKind.On, new DateOnly(2027, 5, 31)), LoanFigures.Payoff(Points(-200, -100, 0, -50, 0, 0)) is var p ? (p.Kind, p.On) : default);

    [Fact]
    public void One_still_owed_at_the_end_is_beyond_what_was_looked_at()
    {
        Assert.Equal(LoanPayoffKind.Beyond, LoanFigures.Payoff(Points(-200, -100)).Kind);
        Assert.Equal(LoanPayoffKind.NothingOwed, LoanFigures.Payoff(Points(0, 0)).Kind);
    }
}
