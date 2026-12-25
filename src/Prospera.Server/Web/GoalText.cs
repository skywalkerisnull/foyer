using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What is said about how a goal is going.</summary>
internal static class GoalText
{
    /// <summary>In a word or two.</summary>
    public static string Status(GoalProgress goal, DateOnly today) => goal.Status switch
    {
        GoalStatus.Reached => goal.IsDebt && goal.Goal.TargetCents == 0 ? "Paid off" : "Reached",
        GoalStatus.OnTrack => "On track",
        GoalStatus.Behind => IsPast(goal, today) ? "Date passed" : "Behind",
        GoalStatus.NoDate => "No date set",
        _ => "No forecast",
    };

    /// <summary>Where the forecast has it, and what would make up what is missing.</summary>
    public static string Outlook(GoalProgress goal, DateOnly today)
    {
        var arrives = goal.ForecastDate is null ? "As things are, the forecast doesn't get there within ten years." : $"As things are, the forecast gets there by the end of {Month(goal.ForecastDate)}.";
        return goal.Status switch
        {
            GoalStatus.Reached => goal.Goal.TargetDate is { } by && by.ToDay() > today ? $"Ahead of {DayText.Short(by)}." : "",
            GoalStatus.OnTrack => $"The forecast gets there by the end of {Month(goal.ForecastDate!)}, and it is wanted by {DayText.Short(goal.Goal.TargetDate)}.",
            GoalStatus.Behind when IsPast(goal, today) => $"It was wanted by {DayText.Short(goal.Goal.TargetDate)}, and {MoneyText.Dollars(goal.ShortCents)} is still to go. {arrives}",
            GoalStatus.Behind => $"The forecast is {MoneyText.Dollars(goal.ShortCents)} short on {DayText.Short(goal.Goal.TargetDate)}. About {MoneyText.Dollars(Up(goal.ExtraWeeklyCents))} more a week would make that up. {arrives}",
            GoalStatus.NoDate => arrives,
            _ => goal.History.Count > 0 && goal.History[^1].Date.ToDay() == today ? "" : "Its account is closed.",
        };
    }

    /// <summary>What the last three months say. Empty once it is reached.</summary>
    public static string Pace(GoalProgress goal)
    {
        if (goal.Status is GoalStatus.Reached or GoalStatus.Unknown && !goal.PaceKnown) return "";
        if (!goal.PaceKnown) return "There isn't a month of records yet to tell its pace from.";
        var (size, up) = (MoneyText.Dollars(Math.Abs(goal.PaceMonthlyCents)), goal.PaceMonthlyCents > 0);
        var moved = goal.PaceMonthlyCents == 0 ? $"Lately {(goal.IsDebt ? "what is owed" : "the account")} hasn't changed"
            : goal.IsDebt ? $"Lately what is owed {(up ? "falls" : "grows")} by about {size} a month"
            : $"Lately the account {(up ? "grows" : "falls")} by about {size} a month";
        return goal.Status == GoalStatus.Reached ? $"{moved}." : goal.PaceDate is { } on ? $"{moved}. At that pace it gets there in {Month(on)}." : $"{moved}. That pace doesn't get there within ten years.";
    }

    private static bool IsPast(GoalProgress goal, DateOnly today) => goal.Goal.TargetDate is { } by && by.ToDay() <= today;

    /// <summary>To the dollar above, so that it is enough.</summary>
    private static long Up(long cents) => (cents + 99) / 100 * 100;

    private static string Month(Google.Type.Date date) => date.ToDay().ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}
