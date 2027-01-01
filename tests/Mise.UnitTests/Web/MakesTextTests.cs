using Mise.Contracts.Recipes.V1;
using Mise.Server.Web;

namespace Mise.UnitTests.Web;

public class MakesTextTests
{
    [Theory]
    [InlineData(1, "quiches", 1, "Makes 1 quiche")]
    [InlineData(1, "sandwiches", 1, "Makes 1 sandwich")]
    [InlineData(2, "large tubs (709 ml)", 1, "Makes 2 large tubs (709 ml)")]
    [InlineData(2, "large tubs (709 ml)", 0.5, "Makes 1 large tub (709 ml)")]
    [InlineData(2, "large tubs (709 ml)", 1.25, "Makes 2½ large tubs (709 ml)")]
    [InlineData(24, "biscuits", 2, "Makes 48 biscuits")]
    [InlineData(1, "loaves", 0, "Makes 1 loaf")]
    public void It_scales_and_one_is_one(double makes, string unit, double factor, string said) =>
        Assert.Equal(said, MakesText.Of(new Recipe { MakesQuantity = makes, MakesUnit = unit }, factor));

    [Fact]
    public void Nothing_said_shows_nothing() => Assert.Null(MakesText.Of(new Recipe { Servings = 4 }, 2));
}
