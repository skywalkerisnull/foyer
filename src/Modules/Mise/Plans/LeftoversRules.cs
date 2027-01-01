using System.Globalization;
using Mise.Contracts.Plans.V1;

namespace Mise.Server.Plans;

/// <summary>
/// Leftovers come from a planned recipe meal eaten 1 to 6 days earlier (or fewer, as the home chose), in any week. They keep in the fridge
/// for as many days as the home says; later ones (a batch cooked once for the week) go in the freezer as it's plated up, which is flagged, not refused.
/// </summary>
public static class LeftoversRules
{
    /// <summary>How long leftovers keep in the fridge until a home says otherwise, as food authorities advise.</summary>
    public const int FridgeDays = 3;

    /// <summary>The longest a home may say they keep there.</summary>
    public const int MostFridgeDays = 5;

    /// <summary>The latest leftovers may ever come after their meal, from the freezer. A home may set it shorter, never longer.</summary>
    public const int MaxDays = 6;

    /// <summary>The flag on leftovers later than the fridge keeps them.</summary>
    public const string FreezeWarning = "Freeze this one when you plate up";
    public const string TitlePrefix = "Leftovers: ";

    private static readonly CultureInfo AuEnglish = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>A meal's kind as far as leftovers go: one that makes several leaves some whatever it's made of, as a recipe does.</summary>
    public static MealKind KindOf(Data.MealEntryEntity meal) => meal.PizzaMm is not null ? MealKind.Recipe : (MealKind)meal.Kind;

    /// <summary>Null when leftovers on <paramref name="leftoversDate"/> may come from the source, no more than <paramref name="latest"/> days on; else why not.</summary>
    public static string? CheckSource(MealKind sourceKind, MealEntryStatus sourceStatus, DateOnly sourceDate, DateOnly leftoversDate, int latest)
    {
        if (sourceKind != MealKind.Recipe) return "Leftovers come from a recipe you cooked.";
        if (sourceStatus != MealEntryStatus.Planned) return "Pick that meal before planning its leftovers.";
        if (leftoversDate <= sourceDate) return "Leftovers have to come after the meal.";
        if (leftoversDate.DayNumber - sourceDate.DayNumber > latest)
            return $"That's more than {(latest == 1 ? "a day" : $"{latest} days")} after the meal: too long.";
        return null;
    }

    /// <summary>Whether leftovers on <paramref name="leftoversDate"/> are later than the <paramref name="keeps"/> days the fridge keeps them, so they're frozen as they're plated up.</summary>
    public static bool PastFridge(DateOnly sourceDate, DateOnly leftoversDate, int keeps) => leftoversDate.DayNumber - sourceDate.DayNumber > keeps;

    /// <summary>Why a move that takes leftovers more than <paramref name="latest"/> days from their meal is refused.</summary>
    public static string Window(int latest) => latest == 1 ? "Leftovers have to be the day after the meal they come from." : $"Leftovers have to stay 1 to {latest} days after the meal they come from.";

    /// <summary>
    /// <paramref name="latest"/>, or as far as leftovers already were before a move: ones planned while the home allowed longer still move along with their meal.
    /// </summary>
    public static int OrAsFar(int latest, DateOnly sourceDate, DateOnly leftoversDate) => Math.Clamp(leftoversDate.DayNumber - sourceDate.DayNumber, latest, MaxDays);

    /// <summary>Why a meal can't be removed by itself while these meals, still to be eaten, are its leftovers.</summary>
    public static string InUseMessage(IReadOnlyList<(DateOnly Date, MealSlot Slot, bool IsDish)> meals) =>
        $"{WhoseLeftovers(meals)} Remove them together, or the leftovers first.";

    /// <summary>"Wednesday's dinner is its leftovers.", or "Wednesday's dinner and part of Friday's lunch are its leftovers." when one is a dish of Friday's.</summary>
    public static string WhoseLeftovers(IReadOnlyList<(DateOnly Date, MealSlot Slot, bool IsDish)> meals)
    {
        var names = meals.Select(m => $"{(m.IsDish ? "part of " : "")}{m.Date.ToString("dddd", AuEnglish)}'s {Notifications.NotificationRules.SlotWord(m.Slot)}").Distinct().ToList();
        var all = names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
        return $"{char.ToUpperInvariant(all[0])}{all[1..]} {(names.Count == 1 && meals[0].Slot != MealSlot.Snacks ? "is" : "are")} its leftovers.";
    }

    /// <summary>"Leftovers: Roast chicken", within the title column's 200 characters.</summary>
    public static string Title(string sourceTitle)
    {
        var title = TitlePrefix + sourceTitle;
        return title.Length > 200 ? title[..200] : title;
    }
}
