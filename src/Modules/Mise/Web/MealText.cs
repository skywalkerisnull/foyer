using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;
using Mise.Server.Web.Components.Ui;

namespace Mise.Server.Web;

/// <summary>
/// Words the plan screens use for meals (en-AU, sentence case). Pure: no services, no clock.
/// </summary>
public static class MealText
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>How often a takeaway place has been ordered from: "Not ordered yet", "Ordered once", "Ordered twice", "Ordered 6 times".</summary>
    public static string Ordered(int count) => count switch
    {
        <= 0 => "Not ordered yet",
        1 => "Ordered once",
        2 => "Ordered twice",
        _ => $"Ordered {count} times",
    };

    /// <summary>The kind's colour. An unspecified kind reads as a recipe (entries made before kinds existed).</summary>
    public static KindTone Tone(MealKind kind) => kind switch
    {
        MealKind.Freezer => KindTone.Freezer,
        MealKind.Leftovers => KindTone.Leftovers,
        MealKind.Takeaway => KindTone.Takeaway,
        _ => KindTone.Recipe,
    };

    /// <summary>The kind's icon; a recipe's is what it's made with, when that's known.</summary>
    public static IconName Icon(MealKind kind, Contracts.Recipes.V1.Equipment equipment = Contracts.Recipes.V1.Equipment.Unspecified) => kind switch
    {
        MealKind.Freezer => IconName.Freezer,
        MealKind.Leftovers => IconName.Leftovers,
        MealKind.Takeaway => IconName.Takeaway,
        MealKind.Note => IconName.Leaf,
        _ => EquipmentText.RecipeIcon(equipment),
    };

    /// <summary>"Recipe", "Freezer", "Leftovers", "Takeaway" or "Quick" (no recipe).</summary>
    public static string Word(MealKind kind) => kind switch
    {
        MealKind.Freezer => "Freezer",
        MealKind.Leftovers => "Leftovers",
        MealKind.Takeaway => "Takeaway",
        MealKind.Note => "Quick",
        _ => "Recipe",
    };

    /// <summary>What a meal is called. The later days of a batch cooked ahead aren't called leftovers: it was made for them (ADR-0019).</summary>
    public static string Title(MealEntry entry) =>
        PrepText.Is(entry) && entry.RecipeTitle.StartsWith(LeftoversRules.TitlePrefix, StringComparison.Ordinal) ? entry.RecipeTitle[LeftoversRules.TitlePrefix.Length..] : entry.RecipeTitle;

    /// <summary>The meal's colour: a meal cooked just for the freezer takes the freezer's, and every day of a batch cooked ahead the recipe's.</summary>
    public static KindTone Tone(MealEntry entry) => entry.FreezerCook ? KindTone.Freezer : PrepText.Is(entry) ? KindTone.Recipe : Tone(entry.Kind);

    public static IconName Icon(MealEntry entry) => entry.FreezerCook ? IconName.Freezer : entry.Pizza is { Each.Length: 0 } ? IconName.PizzaOven : Icon(PrepText.Is(entry) ? MealKind.Recipe : entry.Kind, entry.Equipment);

    /// <summary>For a meal listed as something to cook: what its recipe is made with, whatever kind of meal it is.</summary>
    public static IconName CookIcon(MealEntry entry) => entry.Pizza is { Each.Length: 0 } ? IconName.PizzaOven : EquipmentText.RecipeIcon(entry.Equipment);

    /// <summary>The kind's word, "Freezer cook" for a meal cooked just for the freezer, "Meal prep" for a day of a batch cooked ahead, or "Pizza".</summary>
    public static string Word(MealEntry entry) => entry.FreezerCook ? "Freezer cook" : PrepText.Is(entry) ? "Meal prep" : entry.Pizza is { Each.Length: 0 } ? "Pizza" : entry.MealName.Length > 0 && entry.Kind != MealKind.Freezer ? StartCookingModel.CookRecipeId(entry).Length > 0 ? "Cook" : "No recipe" : Word(entry.Kind);

    /// <summary>What the button to a meal's recipe says: a pizza meal's is its dough's.</summary>
    public static string RecipeWord(MealEntry entry) => entry.Pizza is { Each.Length: 0 } ? "Dough" : "Recipe";

    /// <summary>"6:00 pm" for a meal's serve time ("18:00"); null when it has none.</summary>
    public static string? ServeClock(MealEntry entry) =>
        ServeTimes.TryParse(entry.ServeTime, out var t) && t is { } time ? time.ToString(Wording.Time, Au).ToLowerInvariant() : null;

    /// <summary>"Serve 6:00 pm"; null when the meal has no serve time.</summary>
    public static string? Serve(MealEntry entry) => ServeClock(entry) is { } clock ? $"Serve {clock}" : null;

    /// <summary>"2.9 kg · medium" for a planned roast's weight and doneness, "1.2 kg" with no doneness; null when no weight is kept.</summary>
    public static string? Roast(MealEntry entry) => entry.WeightGrams <= 0 ? null
        : entry.Doneness == Mise.Contracts.Cooking.V1.Doneness.Unspecified ? $"{MealRoasts.KgText(entry.WeightGrams)} kg"
        : $"{MealRoasts.KgText(entry.WeightGrams)} kg · {Cooking.RoastCalculator.DonenessName(entry.Doneness).ToLowerInvariant()}";

    /// <summary>"Monday".</summary>
    public static string DayName(DateOnly date) => date.ToString("dddd", Au);

    /// <summary>"Friday 25".</summary>
    public static string DayAndDate(DateOnly date) => date.ToString("dddd d", Au);

    /// <summary>"Friday 25 December".</summary>
    public static string LongDate(DateOnly date) => date.ToString("dddd d MMMM", Au);

    /// <summary>"Mince, tortillas, cheese and 3 more", for a meal with parts that isn't pizza; null for any other.</summary>
    public static string? Chosen(MealEntry entry)
    {
        if (entry.Lines.Count == 0 || entry.Pizza is not null) return null;
        List<string> names = [.. entry.Lines.OrderByDescending(Plans.MealLines.IsDish).Select(l => l.Name)];
        return MealChoiceText.Capital(names.Count > 4 ? $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more" : MealChoiceText.Words(names));
    }

    /// <summary>
    /// The line under a meal's title: "Recipe · serves 6 + 4 for Monday, 2 extra to freeze", "Leftovers from Sunday", "Meal prep · cooked Sunday",
    /// "Freezer · frozen 3 October", "Takeaway · Two large, one garlic bread". A freezer meal the batch ran short for says
    /// "Freezer · 3 portions for 4"; with people in the household (<paramref name="people"/>), a meal nobody's eating says
    /// "Recipe · nobody's home".
    /// </summary>
    public static string Detail(MealEntry entry, int people = 0)
    {
        if (entry.FreezerCook) return $"Freezer cook · {(entry.ExtraToFreeze == 1 ? "1 portion" : $"{entry.ExtraToFreeze} portions")}";
        // Made for its pizzas, whoever's home. The meal is called "Pizza", so that isn't said again.
        if (entry.Pizza is { } pizza) return PizzaText.Names(pizza);
        if (people > 0 && entry.Servings == 0) return $"{(PrepText.Is(entry) ? Word(entry) : Word(entry.Kind))} · nobody's home";
        if (PizzaText.Reheated(entry) is { } reheated)
        {
            var which = PizzaText.Which(entry.LeftoverPizzas) is { Length: > 0 } named ? $" · {named}" : "";
            return entry.Kind == MealKind.Leftovers && Weeks.TryParse(entry.LeftoversSourceDate, out var night) ? $"Leftovers from {DayName(night)} · {reheated}{which}" : $"{Word(entry.Kind)} · {reheated}{which}";
        }

        // Every day of a batch says the same, whichever of them it's first eaten on (ADR-0019).
        if (PrepText.Is(entry)) return $"{Word(entry)} · {PrepText.Cooked(entry)}";

        // Only part of the meal may be in the freezer, so say which: the rest still has to be made.
        var part = entry.FrozenPart.Length > 0 ? $" · {entry.FrozenPart}" : "";
        switch (entry.Kind)
        {
            case MealKind.Leftovers:
                return Weeks.TryParse(entry.LeftoversSourceDate, out var source) ? $"Leftovers from {DayName(source)}" : "Leftovers";
            case MealKind.Freezer when entry.Servings < entry.ServingsNeeded:
                return $"Freezer · {(entry.Servings == 1 ? "1 portion" : $"{entry.Servings} portions")} for {entry.ServingsNeeded}{part}";
            case MealKind.Freezer:
                return $"Freezer{part}" + (Weeks.TryParse(entry.FrozenOn, out var frozen) ? $" · frozen {frozen.ToString("d MMMM", Au)}" : "");
            case MealKind.Note when Chosen(entry) is { } things:
                return $"{things} · serves {entry.Servings}";
            case MealKind.Note:
                return "Quick · no recipe";
            case MealKind.Takeaway:
                return entry.Note.Length > 0 ? $"Takeaway · {entry.Note}" : "Takeaway";
            default:
                return $"{Chosen(entry) ?? "Recipe"} · {Serves(entry)}";
        }
    }

    /// <summary>"serves 2 + 8 for Tuesday to Friday, 2 extra to freeze".</summary>
    private static string Serves(MealEntry entry)
    {
        var text = $"serves {entry.Servings}";
        var leftovers = entry.Leftovers.Sum(l => l.Servings);
        if (leftovers > 0)
        {
            var days = entry.Leftovers.Select(l => Weeks.TryParse(l.Date, out var d) ? d : default).Where(d => d != default).ToList();
            text += $" + {leftovers} for {(days.Count > 0 ? PrepText.Days(days) : "leftovers")}";
        }

        return entry.ExtraToFreeze > 0 ? $"{text}, {entry.ExtraToFreeze} extra to freeze" : text;
    }

    /// <summary><see cref="DetailBesideKind"/> on the day's sheet, where a batch cooked ahead has its day on a line of its own: how many it serves, on the day it's first eaten.</summary>
    public static string SheetDetail(MealEntry entry, int people = 0) => !PrepText.Is(entry) || (people > 0 && entry.Servings == 0) ? DetailBesideKind(entry, people)
        : entry.Kind == MealKind.Leftovers ? "" : MealChoiceText.Capital(Chosen(entry) is { } things ? $"{things} · {Serves(entry)}" : Serves(entry));

    /// <summary>
    /// <see cref="Detail"/> beside the meal's kind chip, which already says the kind: "Serves 4 + 4 for Monday", not
    /// "Recipe · serves 4 + 4 for Monday"; "" when the kind is all it would say.
    /// </summary>
    public static string DetailBesideKind(MealEntry entry, int people = 0)
    {
        var detail = Detail(entry, people);
        var word = Word(entry);
        if (detail == word) return "";
        if (!detail.StartsWith(word + " · ", StringComparison.Ordinal)) return detail;
        var rest = detail[(word.Length + 3)..];
        return rest.Length == 0 ? rest : char.ToUpper(rest[0], Au) + rest[1..];
    }

    /// <summary>The add panel's main button: "Plan Rosso's Pizza for Friday" once the choice and day are known, else "Plan it".</summary>
    public static string PlanButton(MealKind kind, string? choiceTitle, DateOnly? date) =>
        !string.IsNullOrWhiteSpace(choiceTitle) && date is { } d ? $"Plan {choiceTitle} for {DayName(d)}" : "Plan it";

    /// <summary>The button for <paramref name="count"/> ticked rows: one names it, several count them ("Plan 2 dishes for Friday").</summary>
    public static string PlanButton(MealKind kind, int count, string? firstTitle, DateOnly? date) =>
        count > 1 ? PlanMany(date).Replace("{n}", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            : count == 1 ? PlanButton(kind, firstTitle, date) : PlanButton(kind, null, date);

    /// <summary>The several-rows button with <c>{n}</c> for the count, which panel.js fills in as rows are ticked.</summary>
    public static string PlanMany(DateOnly? date) => date is { } d ? $"Plan {{n}} dishes for {DayName(d)}" : "Plan {n} dishes";
}
