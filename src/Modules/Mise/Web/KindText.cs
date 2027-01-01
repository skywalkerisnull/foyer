using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Cooking;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>What a meal's saved kinds are called, by what the meal is: pizzas for a pizza meal, burgers for burgers, and for one that's the same for everyone, favourites. And where they are. Pure.</summary>
public static class KindText
{
    public static string One(SavedMeal meal) => meal.Several is null ? "favourite" : PizzaRules.One(ChosenMeals.EachOf(meal.Several));
    public static string Title(SavedMeal meal) => meal.Several is null ? "Favourites" : $"Saved {PizzaRules.Many(One(meal))}";
    public static string Add(SavedMeal meal) => $"Add a {One(meal)}";
    public static string Edit(SavedMeal meal) => $"Edit {One(meal)}";
    public static string Placeholder(SavedMeal meal) => meal.Several switch { null => $"{meal.Name} with everything", { Sized: true } => "Margherita", _ => $"House {One(meal)}" };

    /// <summary>What one has: "Roast beef (medium), vegetables (pumpkin, beetroot), gravy".</summary>
    public static string Has(SavedPizza kind) => kind.Toppings.Count == 0 ? "Nothing on it" : string.Join(", ", kind.Toppings.Select(t =>
        kind.Made.FirstOrDefault(m => MealLines.IsMade(t) && m.RecipeId == t.Meal.RecipeId) is { } made && Said(made) is { Length: > 0 } said ? $"{t.Name} ({said})" : t.Name));

    private static string Said(FavouriteRecipe made) => string.Join(", ", [.. made.Picks?.Names ?? [], .. made.Doneness == Doneness.Unspecified ? Array.Empty<string>() : [RoastCalculator.DonenessName(made.Doneness).ToLowerInvariant()]]);

    /// <summary>A meal's page, at its saved kinds.</summary>
    public static string Url(SavedMeal meal) => $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/parts#kinds";
    public static string NewUrl(SavedMeal meal) => $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/kinds/new";
    public static string EditUrl(SavedMeal meal, string kind) => $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/kinds/{Uri.EscapeDataString(kind)}";

    /// <summary>The meal pizzas are made as, for those kept before they belonged to one: the one called pizza, else the first with a size.</summary>
    public static SavedMeal? PizzaMeal(IEnumerable<SavedMeal> meals) => meals.Where(m => m.Several is { Sized: true }).OrderBy(m => PizzaRules.Key(m.Name) != PizzaRules.Pizza).FirstOrDefault();

    /// <summary>A meal as if each of it were made on its own, so that a favourite is chosen as one of several is.</summary>
    public static SavedMeal AsKinds(SavedMeal meal)
    {
        if (meal.Several is not null) return meal;
        var each = meal.Clone();
        each.Several = new MealSeveral();
        foreach (var part in each.Parts) part.Shared = false;
        return each;
    }
}
