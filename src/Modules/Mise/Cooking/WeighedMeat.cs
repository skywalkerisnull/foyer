using Mise.Contracts.Recipes.V1;
using Mise.Server.Pantry;
using Mise.Server.Recipes;

namespace Mise.Server.Cooking;

/// <summary>
/// The line of a weighed recipe that is the meat, at the weight that was entered: whoever put 2.9 kg on the scales isn't told 1.5 kg. It's the first
/// line of at least 400 g that shares a word with the recipe's title, else the only one there is; when neither says which, the lines stay as the
/// recipe has them. Everything after it goes by that line, amounts in the steps too. Pure; mirrored in <c>js/cook-calc.js</c> (<c>weigh</c>).
/// </summary>
public static class WeighedMeat
{
    private const double Least = 400;

    // "Roast potatoes" aren't the roast.
    private static readonly HashSet<string> NoHelp = new(StringComparer.Ordinal) { "roast", "and", "the", "for", "with", "plus" };

    /// <param name="scale">What the plan will scale the lines by: undone here, as the weight is what there is.</param>
    public static CookPlanInput In(CookPlanInput input, double scale, int grams)
    {
        if (grams <= 0 || scale <= 0 || Find(input.Recipe, input.Picks) is not { } at) return input;
        var recipe = input.Recipe.Clone();
        var line = recipe.Ingredients[at];
        (line.Quantity, line.Unit) = grams >= 1000 ? (grams / 1000.0 / scale, "kg") : (grams / scale, "g");
        line.ClearSecondQuantity();
        line.SecondUnit = "";
        return input with { Recipe = recipe, Weighed = line };
    }

    /// <summary>Which line it is, from 0; null when nothing says.</summary>
    internal static int? Find(Recipe recipe, IngredientPicks? picks)
    {
        var meats = IngredientPicking.Used(recipe.Ingredients, picks).Where(l => l.HasQuantity && l.Quantity * (l.Unit == "kg" ? 1000 : l.Unit == "g" ? 1 : 0) >= Least).ToList();
        var title = Telling(recipe.Title);
        var meat = meats.FirstOrDefault(l => Telling(l.Name).Overlaps(title)) ?? (meats.Count == 1 ? meats[0] : null);
        for (var i = 0; i < recipe.Ingredients.Count; i++)
        {
            if (ReferenceEquals(recipe.Ingredients[i], meat)) return i;
        }

        return null;
    }

    private static HashSet<string> Telling(string words) => IngredientMatch.Words(words).Where(w => w.Length >= 3 && !NoHelp.Contains(w)).ToHashSet(StringComparer.Ordinal);
}
