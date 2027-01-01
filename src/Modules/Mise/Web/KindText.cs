using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>What a meal's saved kinds are called, by what the meal is: pizzas for a pizza meal, burgers for burgers, and for one that's the same for everyone, ways of having it. And where they are. Pure.</summary>
public static class KindText
{
    public static string One(SavedMeal meal) => meal.Several is null ? "way to have it" : PizzaRules.One(ChosenMeals.EachOf(meal.Several));
    public static string Title(SavedMeal meal) => meal.Several is null ? "Ways to have it" : $"Saved {PizzaRules.Many(One(meal))}";
    public static string Add(SavedMeal meal) => $"Add a {One(meal)}";
    public static string Edit(SavedMeal meal) => meal.Several is null ? "Edit a way to have it" : $"Edit {One(meal)}";
    public static string Placeholder(SavedMeal meal) => meal.Several switch { null => $"{meal.Name} with everything", { Sized: true } => "Margherita", _ => $"House {One(meal)}" };

    /// <summary>A meal's page, at its saved kinds.</summary>
    public static string Url(SavedMeal meal) => $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/parts#kinds";
    public static string NewUrl(SavedMeal meal) => $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/kinds/new";
    public static string EditUrl(SavedMeal meal, string kind) => $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/kinds/{Uri.EscapeDataString(kind)}";

    /// <summary>The meal pizzas are made as, for those kept before they belonged to one: the one called pizza, else the first with a size.</summary>
    public static SavedMeal? PizzaMeal(IEnumerable<SavedMeal> meals) => meals.Where(m => m.Several is { Sized: true }).OrderBy(m => PizzaRules.Key(m.Name) != PizzaRules.Pizza).FirstOrDefault();

    /// <summary>A meal as if each of it were made on its own, so that one way of having it is chosen as one of several is.</summary>
    public static SavedMeal AsKinds(SavedMeal meal)
    {
        if (meal.Several is not null) return meal;
        var each = meal.Clone();
        each.Several = new MealSeveral();
        foreach (var part in each.Parts) part.Shared = false;
        return each;
    }
}
