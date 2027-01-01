using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Pantry;

namespace Mise.Server.Plans;

/// <summary>"What can we make" for meals made of parts (ADR-0017): each part needs one thing that's here, or that can be made from what's here. Pure.</summary>
public static class MealMatches
{
    private const int MostHave = 12;

    /// <param name="wanted">What was asked about, as asked, with its words.</param>
    /// <param name="onHand">The words of everything in the house.</param>
    /// <param name="makes">For a recipe's id, whether nothing is missing for it, and what of <paramref name="wanted"/> it uses.</param>
    public static IReadOnlyList<MealMatch> Of(IEnumerable<SavedMeal> meals, IReadOnlyList<(string Text, string[] Words)> wanted, IReadOnlyList<string[]> onHand, IReadOnlyDictionary<string, (bool Can, IReadOnlyList<string> Uses)> makes)
    {
        var found = new List<MealMatch>();
        foreach (var meal in meals.Where(m => m.HasChoices))
        {
            var match = new MealMatch { SavedMealId = meal.Id, Name = meal.Name };
            List<string> used = [], have = [];
            foreach (var part in meal.Parts)
            {
                var any = false;
                foreach (var choice in part.Choices)
                {
                    var words = IngredientMatch.Words(choice.Line.Name);
                    var asked = wanted.Where(w => words.Length > 0 && IngredientMatch.IsOnHand(w.Words, words)).Select(w => w.Text).ToList();
                    var here = asked.Count > 0 || choice.Frozen.Count > 0 || (words.Length > 0 && onHand.Any(h => IngredientMatch.IsOnHand(h, words)));
                    if (!here && choice.Line.Meal is { RecipeId.Length: > 0 } of && makes.TryGetValue(of.RecipeId, out var recipe) && recipe.Can) (here, asked) = (true, [.. recipe.Uses]);
                    if (!here) continue;
                    any = true;
                    used.AddRange(asked);
                    have.Add(choice.Line.Name);
                }

                if (!any && part.Required) match.MissingParts.Add(part.ShownWord);
            }

            if (used.Count == 0) continue;
            match.Used.AddRange(wanted.Select(w => w.Text).Where(used.Contains));
            match.Have.AddRange(have.Distinct(StringComparer.OrdinalIgnoreCase).Take(MostHave));
            found.Add(match);
        }

        return [.. found.OrderBy(m => m.MissingParts.Count).ThenByDescending(m => m.Used.Count).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
