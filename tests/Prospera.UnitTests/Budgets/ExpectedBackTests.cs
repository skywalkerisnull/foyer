using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>What a planned payment will pay back, with figures worked out by hand.</summary>
public class ExpectedBackTests
{
    private static readonly Guid Groceries = Guid.NewGuid(), Eating = Guid.NewGuid(), Sam = Guid.NewGuid(), Alex = Guid.NewGuid();

    /// <summary>
    /// From 21 December to 14 January is 25 days. Eating out has $100.00 a week, which is 10,000 x 25 / 7 = $357.14 in them, though $200.00 a week is
    /// spent. Groceries has $250.00 a week, $892.85, but none of it goes on Sam's card.
    /// </summary>
    [Fact]
    public void No_more_of_an_envelope_than_its_own_amount() =>
        Assert.Equal(357_14, ExpectedBack.Least([new(Eating, Sam, 0, 200_00), new(Eating, Sam, 1, 200_00)], Sam, 2, 25, id => id == Eating ? 357_14 : 892_85));

    /// <summary>Sam buys twice what Alex does, so two thirds of the $90.00 is Sam's.</summary>
    [Fact]
    public void Two_people_share_an_envelope()
    {
        BoughtByOther[] bought = [new(Eating, Sam, 0, 200_00), new(Eating, Alex, 0, 100_00)];

        Assert.Equal((60_00, 30_00), (ExpectedBack.Least(bought, Sam, 1, 7, _ => 90_00), ExpectedBack.Least(bought, Alex, 1, 7, _ => 90_00)));
    }

    /// <summary>
    /// Groceries has $892.85 in the 25 days. Sam's card and the household's own have $200.00 a week each, so half of it is Sam's: $446.42.
    /// </summary>
    [Fact]
    public void What_the_budget_buys_itself_has_its_share()
    {
        var household = Guid.NewGuid();

        Assert.Equal(446_42, ExpectedBack.Least([new(Groceries, Sam, 0, 200_00), new(Groceries, household, 0, 200_00)], Sam, 1, 25, _ => 892_85));
    }

    /// <summary>$80.00 and $30.00 in one week, and only $50.00 in the other.</summary>
    [Fact]
    public void The_week_with_the_least_of_all_envelopes_counts()
    {
        BoughtByOther[] bought = [new(Groceries, Sam, 0, 80_00), new(Eating, Sam, 0, 30_00), new(Groceries, Sam, 1, 50_00)];

        Assert.Equal(50_00, ExpectedBack.Least(bought, Sam, 2, 7, _ => 500_00));
        Assert.Equal(0, ExpectedBack.Least(bought, Sam, 3, 7, _ => 500_00));
    }
}
