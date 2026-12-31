using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>How many batches to make, for a recipe made only so (<see cref="Batches"/>). Mirrored in <c>offline-cook.js</c>.</summary>
public static class BatchText
{
    /// <summary>What's chosen for any other size, which is then typed.</summary>
    public const string Other = Batches.Other;

    /// <summary>1, 2 and 3, as far as there can be; anything else is typed.</summary>
    public static IReadOnlyList<int> Choices(Recipe recipe) => [.. Enumerable.Range(1, 3).Where(n => n <= Batches.Most(recipe.Servings))];

    /// <summary>"Makes 3½ large tubs, serves 8."</summary>
    public static string Comes(Recipe recipe, decimal batches)
    {
        var serves = $"erves {Math.Round(batches * Math.Max(recipe.Servings, 1))}.";
        return MakesText.Of(recipe, (double)batches) is { } makes ? $"{makes}, s{serves}" : $"S{serves}";
    }
}
