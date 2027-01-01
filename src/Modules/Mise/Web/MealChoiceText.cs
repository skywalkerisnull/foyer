using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>What the pages say of a meal's parts and what's chosen for them (ADR-0017). Pure.</summary>
public static class MealChoiceText
{
    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    /// <summary>"40 g"; nothing for what has no amount.</summary>
    public static string Amount(Ingredient line) => AmountText.First(line);

    /// <summary>"pick one", "any", "at least 2", "set out for everyone".</summary>
    public static string Rule(SavedMealPart part)
    {
        var rule = !part.PickMany ? part.Required ? "pick one" : "one, or none"
            : part.AtLeast > 1 && part.AtMost > 0 ? $"{part.AtLeast} to {part.AtMost}" : part.AtLeast > 1 ? $"at least {part.AtLeast}" : part.AtMost > 0 ? $"up to {part.AtMost}" : part.Required ? "at least one" : "any";
        return part.AtTable ? rule + ", set out for everyone" : rule;
    }

    /// <summary>What's in a saved meal, in a line: what it always has, or its parts: "Base, sauce, toppings and garnish to choose".</summary>
    public static string Line(SavedMeal meal) => meal.HasChoices ? $"{Capital(Words([.. meal.Parts.Select(p => p.ShownWord.ToLowerInvariant())]))}: choose what you like" : SavedMealForm.Line(meal);

    /// <summary>For each recipe that's in a meal made of parts, the meals: "Pizza and Burgers".</summary>
    public static IReadOnlyDictionary<string, string> PartOf(IEnumerable<SavedMeal> meals) =>
        meals.Where(m => m.HasChoices).SelectMany(m => m.Parts.SelectMany(p => p.Choices).Select(c => c.Line.Meal?.RecipeId ?? "").Where(id => id.Length > 0).Distinct().Select(id => (Id: id, m.Name)))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => Words([.. g.Select(x => x.Name)]), StringComparer.Ordinal);

    /// <summary>Where a meal is opened to be planned, for a day not yet said; one of fixed dishes is planned from the meals page.</summary>
    public static string OpenUrl(SavedMeal meal) => meal.HasChoices ? $"/mise/plan/meal/{Uri.EscapeDataString(meal.Id)}" : $"/mise/meals#meal-{meal.Id}";

    /// <summary>"a, b and c".</summary>
    public static string Words(IReadOnlyList<string> words) => words.Count switch { 0 => "", 1 => words[0], _ => $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}" };

    /// <summary>What a chosen line is and how it comes: "basil pesto (made)", "mince", "ragu (from the freezer)".</summary>
    public static string How(Ingredient line) => line.Meal is { FreezerBatchId.Length: > 0 } ? $"{line.Name} (from the freezer)" : line.Meal is { RecipeId.Length: > 0, Make: false } ? $"{line.Name} (bought)" : line.Name;

    /// <summary>What's on one of several: "Tomato pizza sauce, mozzarella, ham; then basil leaves".</summary>
    public static string On(IEnumerable<Ingredient> lines)
    {
        var (on, after) = (lines.Where(l => !MealLines.IsGarnish(l)).Select(l => l.Name).ToList(), lines.Where(MealLines.IsGarnish).Select(l => l.Name).ToList());
        return Capital(on.Count == 0 ? $"{(after.Count > 0 ? "then " : "")}{string.Join(", ", after)}" : string.Join(", ", on) + (after.Count > 0 ? $"; then {string.Join(", ", after)}" : ""));
    }

    /// <summary>
    /// When something with long waits has to be started for a day: "Start it on Wednesday." Once that's gone by, how long it needs at the least, and
    /// whether there's still time. Null when it's all done on the day.
    /// </summary>
    public static (string Text, bool Late)? StartBy(Recipe recipe, DateOnly day, DateOnly today)
    {
        var waits = recipe.Method.Select(s => LongWait.Of(s.Timing)).OfType<LongWait>().ToList();
        if (waits.Count == 0) return null;
        static int Days(int minutes) => (int)Math.Round(minutes / 1440.0, MidpointRounding.AwayFromZero);
        var (best, least) = (day.AddDays(-Math.Max(1, Days(waits.Sum(w => w.Minutes)))), day.AddDays(-Math.Max(0, Days(waits.Sum(w => w.Shortest)))));
        var it = recipe.Title;
        if (best >= today) return ($"{it}: start it {On(best)}. It's on the plan that day, and you're reminded.", false);
        return least >= today ? ($"{it} is best started {On(best)}, but today still works.", false) : ($"{it} needed starting {On(least)}. Choose a later day, or something quicker.", true);

        string On(DateOnly date) => date == today ? "today" : date == today.AddDays(1) ? "tomorrow" : $"on {MealText.DayName(date)}";
    }

    /// <summary>The page that plans a meal with parts.</summary>
    /// <param name="main">The recipe to begin with as its main.</param>
    public static string PlanUrl(string weekStart, string savedMealId, DateOnly? date, MealSlot slot, string? main = null) =>
        $"/mise/plan/{weekStart}/meal/{Uri.EscapeDataString(savedMealId)}?slot={(int)slot}{(date is { } day ? "&date=" + Weeks.ToText(day) : "")}{(main is null ? "" : "&main=" + Uri.EscapeDataString(main))}";

    /// <summary>The meals <paramref name="recipe"/> can be the main of, with other parts to choose: at most two.</summary>
    public static IReadOnlyList<SavedMeal> MainOf(IEnumerable<SavedMeal> meals, string recipe) =>
        [.. meals.Where(m => m is { HasChoices: true, Several: null, Parts.Count: > 1 } && m.Parts.Any(p => p.Kind == MealPartKind.Main && p.Choices.Any(c => c.Line.Meal is { } l && l.RecipeId == recipe))).Take(2)];

    /// <summary>"Choose its sauce and sides", and which meal's when there are two.</summary>
    public static string ChooseIts(SavedMeal meal, bool named) =>
        $"Choose its {Words([.. meal.Parts.Where(p => p.Kind != MealPartKind.Main).Select(p => p.ShownWord.ToLowerInvariant()).Distinct(StringComparer.Ordinal)])}{(named ? $", as {meal.Name}" : "")}";

    /// <summary>The page that changes what was chosen for a planned one.</summary>
    public static string EditUrl(MealEntry entry) => entry.SavedMealId.Length > 0 || entry.MealName.Length > 0 ? $"/mise/plan/{entry.Date}/chosen/{Uri.EscapeDataString(entry.Id)}" : PizzaText.EditUrl(entry);
}
