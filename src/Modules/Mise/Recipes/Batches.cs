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

    /// <summary>
    /// The servings somebody asked for in batches, "2", or <paramref name="typed"/> when it's another size: "½", "1 1/2", "0.75". The nearest whole number of servings, at least
    /// one and no more than the most batches there can be; null for what isn't an amount.
    /// </summary>
    public static int? Asked(string? makes, string? typed, int recipeServings)
    {
        var text = (makes == Other ? typed : makes)?.Trim();
        if (string.IsNullOrEmpty(text) || !IngredientParser.TryParseQuantity(text, out var batches) || batches <= 0) return null;
        var one = Math.Max(recipeServings, 1);
        return (int)Math.Clamp(Math.Round(Math.Min(batches, Most(one)) * one, MidpointRounding.AwayFromZero), 1, Most(one) * one);
    }

    /// <summary>What <c>makes</c> is for a size that's typed.</summary>
    public const string Other = "other";

    /// <summary>How many batches some servings are: 1.5 of a recipe for 4 is 6.</summary>
    public static decimal Of(int servings, int recipeServings) => (decimal)servings / Math.Max(recipeServings, 1);

    /// <summary>The most batches there can be: 100 servings of them.</summary>
    public static int Most(int recipeServings) => Math.Max(1, 100 / Math.Max(recipeServings, 1));
}
