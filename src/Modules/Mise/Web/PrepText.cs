using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Server.Notifications;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>The words for a meal cooked ahead of the day it's eaten (ADR-0019). Pure.</summary>
public static class PrepText
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>"2 quiches · for lunch Monday to Friday", or "Serves 10 · for Monday's lunch" when the recipe doesn't say what it makes.</summary>
    public static string Line(MealPrep prep)
    {
        List<string> said = [prep.Makes.Length > 0 ? prep.Makes : prep.Servings > 0 ? $"Serves {prep.Servings}" : "", For(prep)];
        if (prep.ExtraToFreeze > 0) said.Add($"{prep.ExtraToFreeze} to freeze");
        return string.Join(" · ", said.Where(s => s.Length > 0));
    }

    /// <summary>"with Green Salad and Bread", for the dishes cooked with it; null without any.</summary>
    public static string? With(MealPrep prep) => prep.Dishes.Count == 0 ? null : $"with {MealChoiceText.Words([.. prep.Dishes])}";

    /// <summary>"Start at 3:00 pm · ready about 4:35 pm".</summary>
    public static string When(MealPrep prep, TimeZoneInfo zone) =>
        $"Start at {CookPlanText.Clock(prep.StartTime.ToDateTimeOffset(), zone)}" + (prep.ReadyTime is { } ready ? $" · ready about {CookPlanText.Clock(ready.ToDateTimeOffset(), zone)}" : "");

    /// <summary>"for lunch Monday to Friday", "for Monday's lunch", "for dinner Monday and lunch Tuesday and Wednesday".</summary>
    public static string For(MealPrep prep)
    {
        if (!Weeks.TryParse(prep.Date, out var cooked)) return "";
        var eaten = prep.Eaten.Select(e => (Day: Weeks.TryParse(e.Date, out var d) ? d : default, e.Slot)).Where(e => e.Day != default).OrderBy(e => e.Day).ToList();
        string Day(DateOnly d) => d.DayNumber - cooked.DayNumber < 7 ? d.ToString("dddd", Au) : d.ToString("ddd d MMM", Au);
        if (eaten.Count == 0) return "";
        if (eaten.Count == 1)
        {
            var slot = NotificationRules.SlotWord(eaten[0].Slot);
            return eaten[0].Day.DayNumber - cooked.DayNumber < 7 ? $"for {Day(eaten[0].Day)}'s {slot}" : $"for {slot} {Day(eaten[0].Day)}";
        }

        return "for " + MealChoiceText.Words([.. eaten.GroupBy(e => e.Slot).Select(g => $"{NotificationRules.SlotWord(g.Key)} {Days([.. g.Select(e => e.Day).Distinct()], Day)}")]);
    }

    private static string Days(IReadOnlyList<DateOnly> days, Func<DateOnly, string> say) =>
        days.Count > 2 && days[^1].DayNumber - days[0].DayNumber == days.Count - 1 ? $"{say(days[0])} to {say(days[^1])}" : MealChoiceText.Words([.. days.Select(say)]);

    /// <summary>"Tuesday", "Tuesday to Friday", "Tuesday and Thursday": the days some leftovers are for.</summary>
    public static string Days(IEnumerable<DateOnly> days) => Days([.. days.Distinct().Order()], d => d.ToString("dddd", Au));

    /// <summary>
    /// One of the days of a batch cooked ahead: its own day, or one it was made to last for. They're shown alike, by the recipe's name and colour, though the later ones are still leftovers to the
    /// API and the fridge. A freezer meal, something simple and pizza keep their own words and say so beside them (<see cref="Ready"/>).
    /// </summary>
    public static bool Is(MealEntry meal) => meal.Kind is MealKind.Recipe or MealKind.Unspecified or MealKind.Leftovers && !meal.FreezerCook && meal.Pizza is null && PizzaText.Reheated(meal) is null && CookedOn(meal) is not null;

    /// <summary>The day it's cooked when that's before the first day it's eaten; else null.</summary>
    public static DateOnly? CookedOn(MealEntry meal) => meal.CookAhead is { } ahead ? Weeks.TryParse(ahead.Date, out var on) ? on : null
        : Weeks.TryParse(meal.LeftoversCookedDate, out var made) && Weeks.TryParse(meal.LeftoversSourceDate, out var first) && made < first ? made : null;

    /// <summary>It's been cooked. A meal's own <c>cooked</c>; what it's from, for a later day.</summary>
    public static bool Made(MealEntry meal) => meal.CookAhead is not null ? meal.Cooked : meal.LeftoversMade;

    /// <summary>"cooked ahead on Sunday" while that's still to do, then "cooked Sunday". Null for a meal cooked on its day.</summary>
    public static string? Cooked(MealEntry meal) => CookedOn(meal) is not { } on ? null : Made(meal) ? $"cooked {on.ToString("dddd", Au)}" : $"cooked ahead on {on.ToString("dddd", Au)}";

    /// <summary>
    /// What a meal cooked ahead says beside its own words: "Cooked ahead on Sunday" while that's still to do, then "Ready to eat · cooked Sunday". Null for a meal cooked on its day, and for
    /// one of a batch's days (<see cref="Is"/>), whose own words say it.
    /// </summary>
    public static string? Ready(MealEntry meal) => Is(meal) ? null : meal.CookAhead is not { } ahead || !Weeks.TryParse(ahead.Date, out var on) ? null
        : meal.Cooked ? $"Ready to eat · cooked {on.ToString("dddd", Au)}" : $"Cooked ahead on {on.ToString("dddd", Au)}";

    /// <summary>It's cooked and its day is still to come (or is today), so nobody has had it yet.</summary>
    public static bool Waiting(MealEntry meal, DateOnly today) => meal is { Cooked: true, CookAhead: not null } && Weeks.TryParse(meal.Date, out var day) && day >= today;
}
