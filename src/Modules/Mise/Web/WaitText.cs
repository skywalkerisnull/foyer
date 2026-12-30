using System.Globalization;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;

namespace Mise.Server.Web;

/// <summary>The words for a long wait and the parts it splits a recipe into. Pure; <c>js/cook-calc.js</c> has <see cref="Length(StepTiming)"/>, <see cref="Range"/> and <see cref="Place"/> too.</summary>
public static class WaitText
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>"2 to 3 days in the fridge", "8 to 12 hours", "1 day on the bench".</summary>
    public static string Length(StepTiming timing) => LongWait.Of(timing) is { } wait ? $"{Range(wait.Shortest, wait.Longest)}{Place(timing.WaitPlace)}" : "";

    /// <summary>The pill: its length, and what's best when it can vary: "2 to 3 days in the fridge, best 3 days".</summary>
    public static string Pill(StepTiming timing) =>
        LongWait.Of(timing) is { } wait && wait.Shortest < wait.Longest ? $"{Length(timing)}, best {Range(wait.Minutes, wait.Minutes)}" : Length(timing);

    public static string Place(WaitPlace place) => place switch { WaitPlace.Fridge => " in the fridge", WaitPlace.Bench => " on the bench", _ => "" };

    /// <summary>"2 to 3 days", "3 days", "18 to 36 hours", "36 hours to 4 days".</summary>
    public static string Range(int shortest, int longest)
    {
        if (shortest == longest) return One(shortest);
        if (shortest % 1440 == 0 && longest % 1440 == 0) return $"{shortest / 1440} to {One(longest)}";
        return shortest % 60 == 0 && longest % 60 == 0 && longest <= 72 * 60 ? $"{shortest / 60} to {longest / 60} hours" : $"{One(shortest)} to {One(longest)}";
    }

    private static string One(int minutes) => minutes % 1440 == 0 ? minutes == 1440 ? "1 day" : $"{minutes / 1440} days"
        : minutes % 60 == 0 ? minutes == 60 ? "1 hour" : $"{minutes / 60} hours" : Time.Format(minutes);

    /// <summary>"Make the dough for Saturday's pizza", or without a name of its own "Start Saturday's pizza" and, for a later part, "Next step for Saturday's pizza".</summary>
    public static string PartTitle(string name, int number, string meal, DateOnly mealDate, DateOnly today) =>
        name.Length > 0 ? $"{name} for {Whose(meal, mealDate, today)}" : number == 1 ? $"Start {Whose(meal, mealDate, today)}" : $"Next step for {Whose(meal, mealDate, today)}";

    /// <summary>"Saturday's pizza", "today's pizza", or "the pizza on Sat 9 Jan" past a week.</summary>
    private static string Whose(string meal, DateOnly date, DateOnly today)
    {
        var name = Notifications.NotificationRules.InSentence(meal);
        return date == today ? $"today's {name}" : date > today && date <= today.AddDays(6) ? $"{date.ToString("dddd", Au)}'s {name}" : $"the {name} on {date.ToString("ddd d MMM", Au)}";
    }

    /// <summary>A part's own words: its name, else what its place says.</summary>
    public static string PartName(CookPlanPart part) => part.Name.Length > 0 ? part.Name : part.WaitEndTime is null ? "The last part" : part.Number == 1 ? "Start" : "Next part";

    /// <summary>"The pizza has waited longer than its 3 days." when a wait is over what it can be, by when the next part is.</summary>
    public static string? TooLong(CookPlan plan)
    {
        var long_ = plan.Steps.FirstOrDefault(s => s.WaitEndTime is not null && LongWait.Of(s.Timing) is { } wait
            && (s.WaitEndTime.ToDateTimeOffset() - s.StartTime.ToDateTimeOffset()).TotalMinutes > wait.Longest + 120);
        return long_ is null ? null : $"That's longer than the {One(LongWait.Of(long_.Timing)!.Longest)} the recipe gives it{Place(long_.Timing.WaitPlace)}: check it's still good.";
    }
}
