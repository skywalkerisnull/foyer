using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Recipes;
using Mise.Server.Web;
using Mise.UnitTests.Web;

namespace Mise.UnitTests.Cooking;

public class WeighedMeatTests
{
    private static Ingredient Line(double quantity, string unit, string name) => new() { Quantity = quantity, Unit = unit, Name = name };

    private static CookPlan Plan(int grams, int servings, string title, params Ingredient[] lines)
    {
        var recipe = CookSamples.RibEye();
        recipe.Title = title;
        recipe.Method[1].Text = "Season the {" + lines[0].Name + "} all over.";
        recipe.Ingredients.AddRange(lines);
        return CookPlanner.Plan(new CookPlanInput(recipe, CookSamples.RibEyeProfile(), servings, grams, Doneness.MediumRare, CookSamples.At(18, 30), null, CookSamples.At(8, 0)));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(4)]
    [InlineData(9)]
    public void The_meat_is_what_was_weighed_whatever_the_servings(int servings)
    {
        var plan = Plan(2900, servings, "Rolled rib eye roast", Line(1.5, "kg", "rolled rib eye roast"), Line(6, "tbsp", "olive oil"));
        Assert.Equal("2.9 kg", CookText.Amount(plan.Ingredients[0]));
        Assert.Equal([0], plan.WeighedIngredients);
        Assert.Contains("Season the 2.9 kg rolled rib eye roast", plan.Steps[1].Text);
        // It isn't "×1.5 of" anything, and the rest go by the servings as ever.
        Assert.Equal("", CookText.ScaledFrom(plan.Ingredients[0], CookText.ScaleOf(plan, 0)));
        Assert.Equal(servings, plan.Ingredients[1].Quantity, 6);
    }

    [Fact]
    public void It_is_the_line_the_title_names_not_the_potatoes()
    {
        var plan = Plan(850, 6, "Roast lamb", Line(2, "kg", "roast potatoes"), Line(1.8, "kg", "lamb shoulder"));
        Assert.Equal(["2 kg", "850 g"], plan.Ingredients.Select(CookText.Amount));
        Assert.Equal([1], plan.WeighedIngredients);
    }

    [Fact]
    public void Where_nothing_says_which_the_recipe_stands()
    {
        var plan = Plan(2900, 6, "Sunday lunch", Line(2, "kg", "potatoes"), Line(1.8, "kg", "lamb shoulder"));
        Assert.Equal(["2 kg", "1.8 kg"], plan.Ingredients.Select(CookText.Amount));
        Assert.Empty(plan.WeighedIngredients);
    }

    [Fact]
    public void Cooked_with_others_each_keeps_its_own()
    {
        var beef = CookSamples.RibEye();
        beef.Ingredients.Add(Line(1.5, "kg", "rolled rib eye roast"));
        var input = new CookPlanInput(beef, CookSamples.RibEyeProfile(), 6, 2900, Doneness.MediumRare, CookSamples.At(18, 30), null, CookSamples.At(8, 0));
        var plan = CookPlanner.Together(input with { Recipe = CookSamples.Bolognese(), Profile = null, WeightGrams = 0 }, [input]);
        var at = Assert.Single(plan.WeighedIngredients);
        Assert.Equal("rolled rib eye roast", plan.Ingredients[at].Name);
        Assert.Equal("2.9 kg", CookText.Amount(plan.Ingredients[at]));
    }
}
