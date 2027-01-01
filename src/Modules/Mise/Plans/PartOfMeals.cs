using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>Which meals a recipe is part of, and which it might well be (ADR-0017). Pure; what it might be is only ever offered.</summary>
public static class PartOfMeals
{
    /// <summary>A part a recipe would do for, and the plain choice there that it's the recipe of ("guacamole"), when there's one.</summary>
    public sealed record Offer(SavedMeal Meal, SavedMealPart Part, SavedMealChoice? Instead);

    public static IReadOnlyList<SavedMeal> Of(IEnumerable<SavedMeal> meals, string recipeId) =>
        [.. meals.Where(m => m.Parts.Any(p => p.Choices.Any(c => c.Line.Meal?.RecipeId == recipeId)) || m.Dishes.Any(d => d.RecipeId == recipeId))];

    /// <summary>At most <paramref name="most"/> places it would go: a dough for what's made by size, what's bought ready that this makes, or "Pizza sauce", which says so.</summary>
    public static IReadOnlyList<Offer> Likely(IEnumerable<SavedMeal> meals, Recipe recipe, int most = 2)
    {
        var found = new List<Offer>();
        var title = Words(recipe.Title);
        foreach (var meal in meals.Where(m => m.HasChoices && !Of([m], recipe.Id).Any()))
        {
            if (meal.Several is { Sized: true })
            {
                if (recipe is { Bases: > 0, BaseMm: > 0 } && meal.Parts.FirstOrDefault(p => p.Kind == MealPartKind.Base) is { } bases)
                {
                    found.Add(new Offer(meal, bases, null));
                    continue;
                }
            }

            if (recipe.Bases > 0) continue;
            var (part, same) = meal.Parts.SelectMany(p => p.Choices.Select(c => (Part: p, Choice: c)))
                .FirstOrDefault(x => x.Choice.Line.Meal is null or { RecipeId.Length: 0 } && ShoppingListBuilder.Key(x.Choice.Line.Name) == ShoppingListBuilder.Key(recipe.Title));
            if (part is not null) found.Add(new Offer(meal, part, same));
            else if (Words(meal.Name) is { Count: > 0 } name && name.IsSubsetOf(title)
                     && meal.Parts.FirstOrDefault(p => Words(p.ShownWord).Concat(Words(PartKinds.Of(p.Kind).Word)).Any(w => w is not ("or" or "main") && title.Contains(w) && !name.Contains(w))) is { } named) found.Add(new Offer(meal, named, null));
        }

        return [.. found.Take(most)];
    }

    /// <summary>The choice that adding it makes: as much as the plain one had, made or still bought.</summary>
    public static SavedMealChoice Choice(Offer offer, Recipe recipe)
    {
        var line = offer.Instead?.Line.Clone() ?? new Ingredient();
        line.Name = recipe.Title;
        line.Meal = new MealLine { Part = offer.Part.Kind, RecipeId = recipe.Id, Make = true };
        return new SavedMealChoice { Line = line, Usual = offer.Instead?.Usual ?? false, CanBuy = offer.Instead is not null };
    }

    private static HashSet<string> Words(string text) => [.. Pantry.IngredientMatch.Words(text)];
}
