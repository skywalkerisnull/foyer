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
        _ when IsEnvelope(goal) => "Stopped",
        _ => "No forecast",
    };

    /// <summary>Whether it is on an envelope, and so held against the envelope's plan instead of the forecast.</summary>
    public static bool IsEnvelope(GoalProgress goal) => goal.Goal.EnvelopeId.Length > 0;

    /// <summary>Whether two goals share an account or an envelope, which then fills them in order.</summary>
    public static bool ShareAPlace(Goal one, Goal other) => one.AccountId == other.AccountId && one.EnvelopeId == other.EnvelopeId;

    /// <summary>When the forecast or the plan has it reached; null when neither does within ten years.</summary>
    public static Google.Type.Date? Expected(GoalProgress goal) => IsEnvelope(goal) ? goal.PlanDate : goal.ForecastDate;

    /// <summary>Where the forecast has it, and what would make up what is missing.</summary>
    public static string Outlook(GoalProgress goal, DateOnly today)
    {
        if (IsEnvelope(goal)) return Plan(goal, today);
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

    /// <summary>The same by an envelope's plan, which has a day and not only a month's end.</summary>
    private static string Plan(GoalProgress goal, DateOnly today)
    {
        var (by, stops) = (goal.Goal.TargetDate, goal.EnvelopeStops);
        var arrives = goal.PlanDate is null ? "As things are, your plan doesn't get there within ten years." : $"As things are, your plan gets there in {Month(goal.PlanDate)}.";
        return goal.Status switch
        {
            GoalStatus.Reached => by is not null && by.ToDay() > today ? $"Ahead of {DayText.Short(by)}." : "",
            GoalStatus.OnTrack => $"Your plan gets there in {Month(goal.PlanDate!)}, and it is wanted by {DayText.Short(by)}.",
            GoalStatus.Behind when IsPast(goal, today) => $"It was wanted by {DayText.Short(by)}, and {MoneyText.Dollars(goal.ShortCents)} is still to go. {arrives}",
            GoalStatus.Behind when stops is not null && stops.ToDay() <= by.ToDay() => $"Its envelope stops on {DayText.Short(stops)}, so nothing is left in it by {DayText.Short(by)}.",
            GoalStatus.Behind when goal.ExtraWeeklyCents == 0 => $"Its envelope hasn't started by {DayText.Short(by)}. {arrives}",
            GoalStatus.Behind => $"Your plan is {MoneyText.Dollars(goal.ShortCents)} short on {DayText.Short(by)}. About {MoneyText.Dollars(Up(goal.ExtraWeeklyCents))} more a week would make that up. {arrives}",
            GoalStatus.NoDate => arrives,
            _ => "Its envelope has stopped, so there is nothing to follow. Bring the envelope back, or delete the goal.",
        };
    }

    /// <summary>Whether the budget has that much more a week to give. Empty when that isn't known, or no more would help.</summary>
    /// <param name="goal">A goal on an envelope.</param>
    /// <param name="budget">What its budget is called: "the joint budget".</param>
    public static string Spare(GoalProgress goal, string budget)
    {
        if (goal.ExtraWeeklyCents == 0 || !goal.NotGivenAJobKnown) return "";
        var (spare, name) = (goal.NotGivenAJobCents, char.ToUpperInvariant(budget[0]) + budget[1..]);
        return spare < 0 ? $"{name} already plans {MoneyText.Format(-spare)} a week more than comes in, so it has to come from another envelope."
            : spare == 0 ? $"All of {budget} has a job already, so it has to come from another envelope."
            : spare < Up(goal.ExtraWeeklyCents) ? $"{name} has only {MoneyText.Format(spare)} a week that isn't given a job, so the rest has to come from another envelope."
            : $"{name} has {MoneyText.Format(spare)} a week that isn't given a job.";
    }

    /// <summary>The weekly amount that would make it, for an envelope that has one now.</summary>
    public static long Raised(GoalProgress goal, long weeklyCents) => weeklyCents + Up(goal.ExtraWeeklyCents);

    /// <summary>The goal an envelope is filling, by what is left in it: the first that isn't reached. Null when all are.</summary>
    public static Goal? Filling(IEnumerable<Goal> goals, long leftCents)
    {
        foreach (var goal in goals)
        {
            if (leftCents < goal.TargetCents) return goal;
            leftCents -= goal.TargetCents;
        }

        return null;
    }

    /// <summary>What the last three months say. Empty once it is reached.</summary>
    public static string Pace(GoalProgress goal)
    {
        if (goal.Status is GoalStatus.Reached or GoalStatus.Unknown && !goal.PaceKnown) return "";
        if (!goal.PaceKnown) return "There isn't a month of records yet to tell its pace from.";
        var (size, up) = (MoneyText.Dollars(Math.Abs(goal.PaceMonthlyCents)), goal.PaceMonthlyCents > 0);
        var moved = goal.PaceMonthlyCents == 0 ? $"Lately {(goal.IsDebt ? "what is owed" : Place(goal))} hasn't changed"
            : goal.IsDebt ? $"Lately what is owed {(up ? "falls" : "grows")} by about {size} a month"
            : $"Lately {Place(goal)} {(up ? "grows" : "falls")} by about {size} a month";
        return goal.Status == GoalStatus.Reached ? $"{moved}." : goal.PaceDate is { } on ? $"{moved}. At that pace it gets there in {Month(on)}." : $"{moved}. That pace doesn't get there within ten years.";
    }

    private static string Place(GoalProgress goal) => IsEnvelope(goal) ? "the envelope" : "the account";

    private static bool IsPast(GoalProgress goal, DateOnly today) => goal.Goal.TargetDate is { } by && by.ToDay() <= today;

    /// <summary>To the dollar above, so that it is enough.</summary>
    public static long Up(long cents) => (cents + 99) / 100 * 100;

    private static string Month(Google.Type.Date date) => date.ToDay().ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}
