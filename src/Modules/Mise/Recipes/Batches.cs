using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Recipes;

/// <summary>
/// How much of a recipe can be made: any number of servings, or only whole batches of it. Pure. Mirrored in <c>cook-calc.js</c>
/// (<c>wholeBatches</c>), so change both together.
/// </summary>
public static class Batches
{
    /// <summary>What the recipe says, else whole batches when it says what it makes: "2 loaves" is no use halved.</summary>
    public static RecipeAmounts Shown(RecipeAmounts said, decimal makesQuantity) =>
        said != RecipeAmounts.Unspecified ? said : makesQuantity > 0 ? RecipeAmounts.Batches : RecipeAmounts.Eaters;

    public static bool Only(Recipe recipe) => recipe.ShownAmounts == RecipeAmounts.Batches;

    /// <summary>The fewest batches of <paramref name="recipeServings"/> that serve <paramref name="servings"/>, and at least one.</summary>
    public static int Count(int servings, int recipeServings) => Math.Max(1, (int)Math.Ceiling(servings / (double)Math.Max(recipeServings, 1)));

    /// <summary><paramref name="servings"/>, taken up to whole batches for a recipe made only so. Never past the 100 servings anything is cooked for.</summary>
    public static int Servings(Recipe recipe, int servings) => Only(recipe) ? Whole(servings, recipe.Servings) : servings;

    /// <summary>The servings in whole batches; nothing stays nothing.</summary>
    public static int Whole(int servings, int recipeServings)
    {
        if (servings <= 0) return servings;
        var one = Math.Max(recipeServings, 1);
        return Math.Min(Count(servings, one), Most(one)) * one;
    }

    /// <summary>The most batches there can be: 100 servings of them.</summary>
    public static int Most(int recipeServings) => Math.Max(1, 100 / Math.Max(recipeServings, 1));
}
