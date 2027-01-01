using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>What the pages say of a pizza meal and its leftovers (ADR-0016). Pure.</summary>
public static class PizzaText
{
    /// <summary>"6 pizzas, 30 cm (12")"; "4 burgers", which have no size.</summary>
    public static string Made(MealPizza meal) => Sized(PizzaRules.Pizzas(meal.Made, meal.Each), meal.SizeShown);

    private static string Sized(string made, string size) => size.Length > 0 ? $"{made}, {size}" : made;

    /// <summary>"Makes 4 pizza bases of 30 cm (12")", at the amounts shown; null for a recipe that isn't a dough.</summary>
    public static string? Bases(Recipe recipe, double factor, bool inches)
    {
        if (recipe.Bases <= 0) return null;
        var many = PizzaAmounts.Bases(recipe.Bases, factor);
        return $"Makes {many} pizza {(many > 1 ? "bases" : "base")} of {PizzaSize.Both(recipe.BaseMm, inches)}";
    }

    /// <summary>"Margherita × 2, Ham".</summary>
    public static string Names(MealPizza meal) => string.Join(", ", meal.Pizzas.Select(p => p.Count > 1 ? $"{p.Name} × {p.Count}" : p.Name));

    /// <summary>"4 that night, 2 for later, 1 left over"; "All 4 that night" when none are kept.</summary>
    public static string Shared(MealPizza meal)
    {
        if (meal.PlannedLater == 0 && meal.Spare == 0) return meal.Made == 1 ? "Eaten that night" : $"All {meal.Made} that night";
        List<string> parts = [$"{meal.EatenTonight} that night"];
        if (meal.PlannedLater > 0) parts.Add($"{meal.PlannedLater} for later");
        if (meal.Spare > 0) parts.Add($"{meal.Spare} left over, not planned yet");
        return string.Join(", ", parts);
    }

    /// <summary>When more are planned than are made: "That's 2 more than you're making: 4 that night and 2 for later, from 4." Null when it works.</summary>
    public static string? Short(MealPizza meal) => meal.Short == 0 ? null
        : $"That's {meal.Short} more than you're making: {meal.EatenTonight} that night and {meal.PlannedLater} for later, from {meal.Made}. Make more, or plan fewer.";

    /// <summary>"2 pizzas, reheated"; null when it isn't leftovers of pizza.</summary>
    public static string? Reheated(MealEntry entry) => entry.LeftoverPizzas.Count == 0 ? null
        : $"{PizzaRules.Pizzas(entry.LeftoverPizzas.Sum(p => p.Count), entry.LeftoverPizzas[0].Each)}, {(entry.Kind == MealKind.Freezer ? "from the freezer" : "reheated")}";

    /// <summary>"Ham, Margherita × 2"; empty when any of them will do.</summary>
    public static string Which(IEnumerable<LeftoverPizza> pizzas) =>
        string.Join(", ", pizzas.Where(p => p.Name.Length > 0).Select(p => p.Count > 1 ? $"{p.Name} × {p.Count}" : p.Name));

    /// <summary>The page that changes a pizza meal.</summary>
    public static string EditUrl(MealEntry entry) => $"/mise/plan/{entry.Date}/pizza?entry={Uri.EscapeDataString(entry.Id)}";

    /// <summary>The page that plans one.</summary>
    public static string NewUrl(string weekStart, DateOnly? date, MealSlot slot) => $"/mise/plan/{weekStart}/pizza?slot={(int)slot}{(date is { } day ? "&date=" + Weeks.ToText(day) : "")}";

    /// <summary>"Started by Sam · 6 pizzas, 30 cm (12")", for a cook.</summary>
    public static string Made(CookPlan plan) => CookPlanText.Scale(plan);
}
