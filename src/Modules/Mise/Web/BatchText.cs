using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>How many whole batches to make, for a recipe made only so (<see cref="Batches"/>). Mirrored in <c>offline-cook.js</c>.</summary>
public static class BatchText
{
    /// <summary>1, 2 and 3, and however many are chosen when that's more.</summary>
    public static IReadOnlyList<int> Choices(Recipe recipe, int chosen) =>
        [.. Enumerable.Range(1, 3).Append(chosen).Where(n => n >= 1 && n <= Batches.Most(recipe.Servings)).Distinct().Order()];

    /// <summary>"1 batch", "2 batches".</summary>
    public static string Count(int batches) => batches == 1 ? "1 batch" : $"{batches} batches";

    /// <summary>"Makes 3½ large tubs, serves 16. It's only made in whole batches."</summary>
    public static string Comes(Recipe recipe, int batches)
    {
        var serves = $"erves {batches * Math.Max(recipe.Servings, 1)}. It's only made in whole batches.";
        return MakesText.Of(recipe, batches) is { } makes ? $"{makes}, s{serves}" : $"S{serves}";
    }
}
