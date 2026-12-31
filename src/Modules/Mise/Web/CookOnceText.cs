using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>How an offer to cook once for two nights is said (ADR-0013). Pure.</summary>
public static class CookOnceText
{
    /// <summary>The most offers on the plan at once. The rest are on their days' sheets.</summary>
    public const int MostShown = 3;

    /// <summary>"Cook Tuesday's Beef curry for Thursday too"; "for Thursday's lunch too" when it's another meal of the day.</summary>
    public static string Offer(CookOncePair pair, DateOnly today)
    {
        var other = pair.First.Slot == pair.Later.Slot ? "" : $"'s {PlanView.SlotName(pair.Later.Slot).ToLowerInvariant()}";
        return $"Cook {Day(pair.First, today)}'s {pair.RecipeTitle} for {Day(pair.Later, today)}{other} too";
    }

    /// <summary>"One cook for 9 instead of two. Thursday's comes from the fridge."</summary>
    public static string Saves(CookOncePair pair, DateOnly today)
    {
        var with = new[] { pair.First.WithTitle, pair.Later.WithTitle }.Where(t => t.Length > 0).Distinct().ToList();
        var beside = with.Count > 0 ? $"With {string.Join(", then ", with)}. " : "";
        var later = Capital(Day(pair.Later, today));
        return $"{beside}One cook for {pair.First.Servings + pair.Later.Servings} instead of two. {(pair.Freeze ? $"Freeze {later}'s {pair.Later.Servings} as you plate up." : $"{later}'s comes from the fridge.")}";
    }

    /// <summary>On the sheet of either meal once it's accepted: "Cooked for Thursday too", "Cooked with Tuesday's".</summary>
    public static string Accepted(CookOncePair pair, string entryId, DateOnly today) =>
        entryId == pair.First.EntryId ? $"Cooked for {Day(pair.Later, today)} too" : $"Cooked with {Day(pair.First, today)}'s";

    /// <summary>"today", "Thursday", or "Thursday 31" when that's a week off or more.</summary>
    private static string Day(CookOnceMeal meal, DateOnly today) => !Weeks.TryParse(meal.Date, out var date) ? meal.Date
        : date == today ? "today" : date < today.AddDays(7) ? MealText.DayName(date) : MealText.DayAndDate(date);

    private static string Capital(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];
}
