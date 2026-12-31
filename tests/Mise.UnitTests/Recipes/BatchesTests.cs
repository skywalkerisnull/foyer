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
    public void The_choices_are_one_two_and_three_and_any_more_chosen()
    {
        Assert.Equal([1, 2, 3], BatchText.Choices(Gelato(), 1));
        Assert.Equal([1, 2, 3, 5], BatchText.Choices(Gelato(), 5));
        Assert.Equal([1], BatchText.Choices(Gelato(60), 1));
        Assert.Equal("Makes 3½ large tubs, serves 16. It's only made in whole batches.", BatchText.Comes(Gelato(), 2));
        Assert.Equal("Serves 8. It's only made in whole batches.", BatchText.Comes(new Recipe { Servings = 8 }, 1));
    }

    [Fact]
    public void The_recipe_page_shows_one_batch_until_asked_for_more()
    {
        Assert.Equal(8, RecipeEatersQuery.Shown(Gelato(), null, [], []));
        Assert.Equal(16, RecipeEatersQuery.Shown(Gelato(), 9, [], []));
        Assert.Equal(9, RecipeEatersQuery.Shown(Gelato(amounts: RecipeAmounts.Eaters), 9, [], []));
    }
}
