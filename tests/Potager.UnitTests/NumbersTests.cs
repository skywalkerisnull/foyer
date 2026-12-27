using Potager.Links;
using Potager.Rules;
using Potager.Web;

namespace Potager.UnitTests;

public class NumbersTests
{
    [Theory]
    [InlineData("1,500", 1500)]
    [InlineData("1,500.5", 1500.5)]
    [InlineData("12,000,000", 12000000)]
    [InlineData("1,5", 1.5)]
    [InlineData("1,25", 1.25)]
    [InlineData("1,2505", 1.2505)]
    [InlineData("0,500", 0.5)] // no thousands begin with nothing
    [InlineData(" 1.500 ", 1.5)]
    [InlineData("750", 750)]
    [InlineData("1,5,0", 0)]
    [InlineData("1,500,5", 0)]
    [InlineData("1.5,000", 0)]
    [InlineData("lots", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void Three_digits_after_a_comma_are_thousands(string? box, double amount) => Assert.Equal(amount, Numbers.Amount(box));

    /// <summary>As Mise has them: ShoppingListBuilder.Key.</summary>
    [Theory]
    [InlineData("Radishes", "radish"), InlineData("Peaches", "peach"), InlineData("Tomatoes", "tomato"), InlineData("Strawberries", "strawberry"), InlineData("Snow  peas", "snow pea"), InlineData("Cress", "cress"), InlineData("Asparagus", "asparagus"), InlineData("Figs", "fig")]
    public void A_plant_has_the_key_mise_gives_it(string name, string key) => Assert.Equal(key, MisePantry.Key(name));

    [Theory]
    [InlineData(0, true), InlineData(14, true), InlineData(15, false), InlineData(-1, false)]
    public void Only_what_was_picked_lately_is_for_the_pantry(int daysAgo, bool fresh)
    {
        var today = new DateOnly(2027, 1, 10);
        Assert.Equal(fresh, HarvestRules.ForPantry(today.AddDays(-daysAgo), today));
    }
}
