using Mise.Contracts.Recipes.V1;
using Mise.Server.Products;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Recipes;

public class StarterRecipesTests
{
    private static readonly StarterRecipes All = StarterRecipes.Default;

    public static TheoryData<string> Ids => new(All.Recipes.Select(r => r.StarterId));

    [Theory]
    [MemberData(nameof(Ids))]
    public void Each_is_a_recipe_mise_would_take_with_the_amounts_in_its_steps_found(string id)
    {
        var starter = All.Recipes.Single(r => r.StarterId == id);
        Assert.Empty(RecipeValidator.Validate(starter.Recipe));
        Assert.NotEmpty(starter.Shows);
        Assert.NotEmpty(starter.Recipe.Description);
        Assert.Empty(starter.Recipe.SourceUrl);
        Assert.All(starter.Recipe.Ingredients, i => Assert.True(i.HasQuantity, $"{id}: {i.OriginalText}"));
    }

    [Fact]
    public void Between_them_they_show_what_a_recipe_can_do()
    {
        var recipes = All.Recipes.Select(r => r.Recipe).ToList();
        var steps = recipes.SelectMany(r => r.Method).ToList();
        Assert.Contains(steps, s => s.Timing.WaitPlace == WaitPlace.Freezer);
        Assert.Contains(steps, s => s.Timing.WaitPlace == WaitPlace.Fridge);
        Assert.Contains(steps, s => s.Timing.Kind == StepTimingKind.RoastGuide);
        Assert.Contains(steps, s => s.Appliance == Appliance.AirFryer);
        Assert.Contains(recipes, r => r.Batchable);
        Assert.Contains(recipes, r => r.MakesQuantity > 0);
        Assert.Contains(recipes.SelectMany(r => r.Ingredients), i => i.PickGroup.Length > 0 && !i.PickedByDefault);
        Assert.Contains(recipes.SelectMany(r => r.Ingredients), i => i.HasSecondQuantity);
        Assert.Contains(recipes.SelectMany(r => r.Ingredients), i => i.Name.Contains("egg yolk", StringComparison.Ordinal));
        Assert.Contains(recipes.SelectMany(r => r.Ingredients), i => i.Name.Contains("egg white", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_product_is_one_at_coles_that_some_starter_uses()
    {
        var names = All.Recipes.SelectMany(r => r.Recipe.Ingredients).Select(i => IngredientNames.Plain(i.Name)).ToHashSet();
        Assert.All(All.Products, p =>
        {
            var read = ProductAddress.Read(p.Url);
            Assert.Equal(p.Stockcode, read?.Stockcode);
            Assert.True(p.PackQuantity > 0);
            Assert.Contains(IngredientNames.Plain(p.Ingredient), names);
        });
        // Water comes from the tap, and the rest aren't in the search Mise uses (the joint is one for the butcher).
        var covered = All.Products.Select(p => IngredientNames.Plain(p.Ingredient)).ToHashSet();
        Assert.Equal(["basil leave", "dry red wine", "green peppercorn in brine", "pine nut", "rolled rib eye roast", "water"], names.Except(covered).Order());
    }

    [Fact]
    public void Each_meals_dishes_are_starters_the_main_first()
    {
        Assert.All(All.Meals, m => Assert.All(m.StarterIds, id => Assert.Contains(All.Recipes, r => r.StarterId == id)));
        Assert.All(All.Meals, m => Assert.Equal(Course.Main, All.Recipes.Single(r => r.StarterId == m.StarterIds[0]).Recipe.Course));
    }
}
