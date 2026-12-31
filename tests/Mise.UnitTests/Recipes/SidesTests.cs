using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Recipes;

public class SidesTests
{
    [Theory]
    [InlineData(Course.Main, "", true)]
    [InlineData(Course.Entree, "", true)]
    [InlineData(Course.Sauce, "", false)]
    [InlineData(Course.Side, "", false)]
    [InlineData(Course.Dessert, "", false)]
    [InlineData(Course.Unspecified, "", true)]
    [InlineData(Course.Unspecified, "dessert", false)]
    [InlineData(Course.Unspecified, "italian,side dish", false)]
    [InlineData(Course.Unspecified, "pasta", true)]
    // What it's served as beats a tag.
    [InlineData(Course.Main, "dessert", true)]
    public void Left_alone_it_goes_by_what_its_served_as_then_its_tags(Course course, string tags, bool offered) =>
        Assert.Equal(offered, Sides.Offered(SidesOffer.Unspecified, course, tags.Split(',')));

    [Fact]
    public void What_the_recipe_says_wins()
    {
        Assert.True(Sides.Offered(SidesOffer.Yes, Course.Dessert, ["dessert"]));
        Assert.False(Sides.Offered(SidesOffer.No, Course.Main, []));
    }
}
