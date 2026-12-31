using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.UnitTests.Recipes;

public class BatchesTests
{
    private static Recipe Gelato(int servings = 8, RecipeAmounts amounts = RecipeAmounts.Batches) =>
        new() { Title = "Gelato", Servings = servings, ShownAmounts = amounts, MakesQuantity = 1.75, MakesUnit = "large tubs" };

    [Theory]
    [InlineData(RecipeAmounts.Unspecified, 0, RecipeAmounts.Eaters)]
    [InlineData(RecipeAmounts.Unspecified, 2, RecipeAmounts.Batches)] // it says what it makes
    [InlineData(RecipeAmounts.Eaters, 2, RecipeAmounts.Eaters)]
    [InlineData(RecipeAmounts.Batches, 0, RecipeAmounts.Batches)]
    public void Whole_batches_when_the_recipe_says_so_or_says_what_it_makes(RecipeAmounts said, int makes, RecipeAmounts shown) =>
        Assert.Equal(shown, Batches.Shown(said, makes));

    [Theory]
    [InlineData(2, 8, 8)]
    [InlineData(8, 8, 8)]
    [InlineData(9, 8, 16)]
    [InlineData(100, 8, 96)] // never past the 100 anything is cooked for
    [InlineData(5, 60, 60)]
    [InlineData(0, 8, 0)]
    public void Servings_go_up_to_whole_batches(int wanted, int recipe, int whole)
    {
        Assert.Equal(whole, Batches.Servings(Gelato(recipe), wanted));
        Assert.Equal(wanted, Batches.Servings(Gelato(recipe, RecipeAmounts.Eaters), wanted));
    }

    [Fact]
    public void The_choices_are_one_two_and_three_and_the_rest_is_typed()
    {
        Assert.Equal([1, 2, 3], BatchText.Choices(Gelato()));
        Assert.Equal([1], BatchText.Choices(Gelato(60)));
        Assert.Equal("Makes 3½ large tubs, serves 16.", BatchText.Comes(Gelato(), 2));
        Assert.Equal("Serves 8.", BatchText.Comes(new Recipe { Servings = 8 }, 1));
    }

    [Theory]
    [InlineData("2", null, 16)]
    [InlineData("other", "½", 4)]
    [InlineData("other", "1/2", 4)]
    [InlineData("other", "1 1/2", 12)]
    [InlineData("other", "1½", 12)]
    [InlineData("other", " 0.75 ", 6)]
    [InlineData("other", "0,25", 2)]
    [InlineData("other", "0.01", 1)] // never nothing
    [InlineData("other", "0.3", 2)] // the nearest whole serving
    [InlineData("other", "999999999", 96)]
    [InlineData("other", "a few", null)]
    [InlineData("other", "-1", null)]
    [InlineData("other", "0", null)]
    [InlineData("other", "", null)]
    [InlineData("recipe", null, null)]
    [InlineData(null, "3", null)]
    public void Any_size_can_be_asked_for(string? makes, string? typed, int? servings) => Assert.Equal(servings, Batches.Asked(makes, typed, 8));

    [Fact]
    public void The_recipe_page_goes_by_the_size_typed()
    {
        Assert.Equal(12, RecipeEatersQuery.Shown(Gelato(), null, [], [], "other", "1½"));
        Assert.Equal(8, RecipeEatersQuery.Shown(Gelato(), null, [], [], "other", "lots"));
    }

    [Fact]
    public void The_recipe_page_shows_one_batch_until_asked_for_more()
    {
        Assert.Equal(8, RecipeEatersQuery.Shown(Gelato(), null, [], []));
        Assert.Equal(16, RecipeEatersQuery.Shown(Gelato(), 9, [], []));
        Assert.Equal(9, RecipeEatersQuery.Shown(Gelato(amounts: RecipeAmounts.Eaters), 9, [], []));
    }
}
