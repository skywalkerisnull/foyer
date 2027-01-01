using System.Text.RegularExpressions;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>"Makes 2 large tubs": what a recipe comes to at the amounts being cooked, beside who it serves.</summary>
public static partial class MakesText
{
    /// <summary>Null when the recipe doesn't say.</summary>
    public static string? Of(Recipe recipe, double factor) => Count(recipe, factor) is { } many ? $"Makes {many}" : null;

    /// <summary>"2 large tubs". Null when the recipe doesn't say.</summary>
    public static string? Count(Recipe recipe, double factor)
    {
        if (recipe.MakesQuantity <= 0 || recipe.MakesUnit.Length == 0) return null;
        var many = recipe.MakesQuantity * (factor > 0 ? factor : 1);
        // The word that's counted is the last one before any brackets: "large tubs (709 ml)".
        var unit = many > 1.02 ? recipe.MakesUnit : Counted().Replace(recipe.MakesUnit, m => m.Value.EndsWith("aves", StringComparison.Ordinal) ? m.Value[..^3] + "f" : ShoppingListBuilder.Singular(m.Value), 1);
        return $"{QuantityFormatter.Format(many)} {unit}";
    }

    [GeneratedRegex(@"\p{L}+(?=\s*(?:\(|$))")]
    private static partial Regex Counted();
}
