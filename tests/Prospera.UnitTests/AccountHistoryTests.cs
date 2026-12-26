using Prospera.Server.Accounts;

namespace Prospera.UnitTests;

public sealed class AccountHistoryTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static AccountHistory Of(bool valued, long opening, params (DateOnly, long)[] days) => new(valued, opening, null, days);

    [Fact]
    public void An_older_account_is_measured_over_three_months() => Assert.Equal((300_00, new(2026, 9, 28), Today),
        Of(false, 100_00, (new(2026, 1, 1), 100_00), (new(2026, 9, 28), 500_00), (new(2026, 12, 1), 800_00)).Gained(Today));

    [Fact]
    public void Money_that_came_after_an_empty_opening_is_where_it_begins() => Assert.Equal((200_00, new(2026, 11, 12), Today),
        Of(false, 0, (new(2026, 1, 1), 0), (new(2026, 11, 12), 10_000_00), (new(2026, 12, 1), 10_200_00)).Gained(Today));

    [Fact]
    public void Values_three_months_apart_are_needed()
    {
        Assert.Null(Of(true, 0, (new(2026, 9, 21), 1_00), (new(2026, 12, 20), 2_00)).Gained(Today));
        Assert.Equal((1_00, new(2026, 9, 20), new(2026, 12, 20)), Of(true, 0, (new(2026, 9, 20), 1_00), (new(2026, 11, 1), 9_00), (new(2026, 12, 20), 2_00)).Gained(Today));
        Assert.Null(Of(true, 0).Gained(Today));
    }

    [Fact]
    public void A_balance_holds_until_the_next_day_with_a_record()
    {
        var history = Of(false, -1_00, (new(2026, 1, 1), -1_00), (new(2026, 2, 1), -6_00), (new(2026, 3, 1), 0)) with { ClosedOn = new(2026, 4, 1) };
        Assert.Equal([null, -1_00, -6_00, 0, null], new DateOnly[] { new(2025, 12, 31), new(2026, 1, 31), new(2026, 2, 1), new(2026, 4, 1), new(2026, 4, 2) }.Select(history.On));
        Assert.Equal(-6_00, history.Lowest);
    }
}
