using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>What starting weeks on another day would do, in the family's own weeks and numbers. Pure.</summary>
public static class WeekStartText
{
    public static IReadOnlyList<string> Lines(PreviewWeekStartResponse preview)
    {
        var lines = new List<string> { $"Your week will be {preview.Starts} to {(DayOfWeek)(((int)Enum.Parse<DayOfWeek>(preview.Starts) + 6) % 7)}." };
        lines.AddRange(preview.Begun.Select(list => $"The list for {Week(list.WeekStart)} has been begun, so it keeps its meals, even any outside its new dates{With(list)}. It becomes {Week(list.Becomes)}."));
        if (preview.MealsMoving > 0)
        {
            lines.Add(preview.PutsBack ? $"{Meals(preview.MealsMoving)} back to the list {(preview.MealsMoving == 1 ? "it was" : "they were")} on, or to the week of {(preview.MealsMoving == 1 ? "its date" : "their dates")}."
                : $"{Meals(preview.MealsMoving)} to the list for the week of {(preview.MealsMoving == 1 ? "its date" : "their dates")}.");
        }

        if (preview.MealsJoining > 0) lines.Add($"{(preview.MealsJoining == preview.MealsMoving ? "That's" : $"{preview.MealsJoining} of them {(preview.MealsJoining == 1 ? "goes" : "go")}")} to a list that has been begun, so look at it afterwards: there may be more to buy.");
        lines.Add("Past weeks change too. No meal changes its day.");
        lines.Add("You can put it back.");
        return lines;
    }

    private static string Meals(int n) => n == 1 ? "1 planned meal goes" : $"{n} planned meals go";

    private static string With(BegunList list)
    {
        var what = new List<string>();
        if (list.Ticks > 0) what.Add(list.Ticks == 1 ? "1 tick" : $"{list.Ticks} ticks");
        if (list.PacksSent > 0) what.Add($"the {(list.PacksSent == 1 ? "pack" : $"{list.PacksSent} packs")} sent to Coles");
        if (list.Shopped) what.Add("its \u201cshopped\u201d mark");
        return what.Count == 0 ? "" : $", with {(what.Count == 1 ? what[0] : $"{string.Join(", ", what[..^1])} and {what[^1]}")}";
    }

    private static string Week(string start) => Weeks.TryParse(start, out var day) ? PlanView.WeekRange(day) : start;
}
