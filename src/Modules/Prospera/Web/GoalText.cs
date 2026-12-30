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
        GoalStatus.Behind => IsToday(goal, today) ? "Due today" : IsPast(goal, today) ? "Date passed" : IsThere(goal) ? "Falls short" : "Behind",
        GoalStatus.NoDate => "No date set",
        _ when IsEnvelope(goal) => "Stopped",
        _ => "No forecast",
    };

    /// <summary>All of them in a sentence or two: how many are on track, and what the first that isn't needs.</summary>
    public static string Together(IReadOnlyList<GoalProgress> goals)
    {
        var dated = goals.Where(g => g.Status is GoalStatus.Reached or GoalStatus.OnTrack or GoalStatus.Behind).ToList();
        var well = dated.Count(g => g.Status != GoalStatus.Behind);
        var needs = goals.FirstOrDefault(g => g.Status == GoalStatus.Behind && g.ExtraWeeklyCents > 0);
        return Join(
            dated.Count == 0 ? "Give a goal a date to see whether it is on track."
            : well == goals.Count ? goals.Count == 1 ? "It is on track." : $"All {goals.Count} are on track."
            : $"{(well == 0 ? "None" : $"{well}")} of {goals.Count} {(well == 1 ? "is" : "are")} on track.",
            needs is null ? "" : $"{needs.Goal.Name} needs {MoneyText.Dollars(Up(needs.ExtraWeeklyCents))} more a week.");
    }

    /// <summary>In a row: when it gets there and when it is wanted, or what would make it.</summary>
    public static string Next(GoalProgress goal, DateOnly today)
    {
        var by = goal.Goal.TargetDate is { } date ? DayText.Short(date) : "";
        if (goal.Status == GoalStatus.Reached) return "";
        if (goal.ExtraWeeklyCents > 0) return More(goal);
        var there = Expected(goal, today) is { } on ? $"{(IsEnvelope(goal) ? "Your plan" : "Forecast")}: {Month(on)}" : "";
        return there.Length > 0 && by.Length > 0 ? $"{there}, wanted by {by}" : there.Length > 0 ? there : by.Length > 0 ? $"Wanted by {by}" : "";
    }

    /// <summary>What more a week would make it, and on top of what: beside "$0 of $9,000", "$6 more a week" alone reads as if it made all of that.</summary>
    public static string More(GoalProgress goal) =>
        $"On top of {(IsEnvelope(goal) ? "your plan" : "what's forecast")}, {MoneyText.Dollars(Up(goal.ExtraWeeklyCents))} more a week makes it{(goal.Goal.TargetDate is { } by ? $" by {DayText.Short(by)}" : "")}";

    /// <summary>Whether it is on an envelope, and so held against the envelope's plan instead of the forecast.</summary>
    public static bool IsEnvelope(GoalProgress goal) => goal.Goal.EnvelopeId.Length > 0;

    /// <summary>Whether two goals share an account or an envelope, which then fills them in order.</summary>
    public static bool ShareAPlace(Goal one, Goal other) => one.AccountId == other.AccountId && one.EnvelopeId == other.EnvelopeId;

    /// <summary>
    /// When the forecast or the plan has it reached; null when neither does within ten years, or when what is due takes it below again
    /// before it is wanted.
    /// </summary>
    public static Google.Type.Date? Expected(GoalProgress goal, DateOnly today) => IsMetThenShort(goal, today) ? null : IsEnvelope(goal) ? goal.PlanDate : goal.ForecastDate;

    /// <summary>Where the forecast, or an envelope's plan, has it, and what would make up what is missing.</summary>
    public static string Outlook(GoalProgress goal, DateOnly today)
    {
        var (by, stops, line) = (goal.Goal.TargetDate, goal.EnvelopeStops, IsEnvelope(goal) ? "your plan" : "the forecast");
        var day = by is null ? "" : DayText.Short(by);
        var ends = !IsPast(goal, today) && stops is not null && by is not null && stops.ToDay() <= by.ToDay();
        return goal.Status switch
        {
            GoalStatus.Reached when !HasOutlook(goal) => "",
            GoalStatus.Reached when by is not null && by.ToDay() > today => $"Ahead of {day}.",
            GoalStatus.Reached => goal.ShortAgainDate is { } on ? $"There now, but what is due takes it below again in {Month(on)}." : "",
            GoalStatus.OnTrack when !IsEnvelope(goal) && (goal.ForecastDate is null || Months(goal.ForecastDate) > Months(by!)) => $"The forecast has it on {day}, when it is wanted.",
            GoalStatus.OnTrack => $"{Upper(line)} gets there {When(goal)}, and it is wanted by {day}.",
            GoalStatus.Behind when IsToday(goal, today) => Join($"It is wanted today, and {Short(goal)} is still to go.", Arrives(goal, line)),
            GoalStatus.Behind when IsPast(goal, today) => Join($"It was wanted by {day}, and {Short(goal)} is still to go.", Arrives(goal, line)),
            GoalStatus.Behind when ends => $"{(IsThere(goal) ? "There now, but its" : "Its")} envelope stops on {DayText.Short(stops!)}, so nothing is left in it by {day}.",
            GoalStatus.Behind when goal.ExtraWeeklyCents == 0 => $"Its envelope hasn't started by {day}. {Arrives(goal, line)}",
            GoalStatus.Behind => Join(
                IsThere(goal) ? $"There now, but {Short(goal)} short on {day}." : $"{Upper(line)} is {Short(goal)} short on {day}.",
                $"About {MoneyText.Dollars(Up(goal.ExtraWeeklyCents))} more a week would make that up.",
                IsThere(goal) ? "" : IsMetThenShort(goal, today) ? $"It gets there in {Month(goal.ReachedDate)}, but what is due after that takes it below again." : Arrives(goal, line)),
            GoalStatus.NoDate => Join(Arrives(goal, line), goal.ShortAgainDate is { } on && Expected(goal, today) is { } first && on.ToDay() > first.ToDay() ? $"What is due after that takes it below again in {Month(on)}." : ""),
            _ when IsEnvelope(goal) => "Its envelope has stopped, so there is nothing to follow. Bring the envelope back, or delete the goal.",
            _ => goal.History.Count > 0 && goal.History[^1].Date.ToDay() == today ? "" : "Its account is closed.",
        };
    }

    /// <summary>When it gets there as things are. Empty when nothing looks ahead.</summary>
    private static string Arrives(GoalProgress goal, string line) => !HasOutlook(goal) ? ""
        : (IsEnvelope(goal) ? goal.PlanDate : goal.ForecastDate) is not null ? $"As things are, {line} gets there {When(goal)}."
        : goal.ReachedDate is { } on ? $"As things are, {line} gets there in {Month(on)}, but not for long."
        : $"As things are, {line} doesn't get there within ten years.";

    /// <summary>A plan has a day, and the forecast a month's end.</summary>
    private static string When(GoalProgress goal) => IsEnvelope(goal) ? $"in {Month(goal.PlanDate)}" : $"by the end of {Month(goal.ForecastDate)}";

    private static bool HasOutlook(GoalProgress goal) => goal.Forecast.Count + goal.Plan.Count > 0;

    /// <summary>Whether it is reached now, whatever is to come.</summary>
    private static bool IsThere(GoalProgress goal) => goal.ProgressBp == 10_000;

    /// <summary>Whether it is there by its date, but not on it.</summary>
    private static bool IsMetThenShort(GoalProgress goal, DateOnly today) =>
        goal.Status == GoalStatus.Behind && goal.Goal.TargetDate is { } by && by.ToDay() > today && goal.ReachedDate is { } on && on.ToDay() <= by.ToDay();

    /// <summary>To the dollar above, so that it is never nothing.</summary>
    private static string Short(GoalProgress goal) => MoneyText.Dollars(Up(goal.ShortCents));

    private static string Join(params IEnumerable<string> sentences) => string.Join(" ", sentences.Where(s => s.Length > 0));

    private static string Upper(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static int Months(Google.Type.Date date) => 12 * date.Year + date.Month;

    /// <summary>That a goal on an envelope may count the same money. Empty when nothing is set aside.</summary>
    /// <param name="goal">A goal on an account.</param>
    /// <param name="budget">What the budget that spends from the account is called: "the joint budget".</param>
    /// <param name="accounts">How many accounts that budget spends from.</param>
    public static string SetAside(GoalProgress goal, string budget, int accounts) => goal.SetAsideCents == 0 ? ""
        : $"{Upper(budget)} has {MoneyText.Format(goal.SetAsideCents)} set aside in envelopes, held in this account{(accounts > 1 ? " and its others" : "")}. A goal on one of those envelopes counts that money too.";

    /// <summary>Whether the budget has that much more a week to give. Empty when that isn't known, or no more would help.</summary>
    /// <param name="goal">A goal on an envelope.</param>
    /// <param name="budget">What its budget is called: "the joint budget".</param>
    public static string Spare(GoalProgress goal, string budget)
    {
        if (goal.ExtraWeeklyCents == 0 || !goal.NotGivenAJobKnown) return "";
        var (spare, name) = (goal.NotGivenAJobCents, Upper(budget));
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

    /// <summary>What the last three months say, or an account's recorded values. Empty once it is reached.</summary>
    public static string Pace(GoalProgress goal)
    {
        if (goal.Status is GoalStatus.Reached or GoalStatus.Unknown && !goal.PaceKnown) return "";
        if (!goal.PaceKnown && goal.RecordedValues) return "It needs recorded values at least three months apart to tell its pace from.";
        if (!goal.PaceKnown) return "There isn't a month of records yet to tell its pace from.";
        var (size, up) = (MoneyText.Dollars(Math.Abs(goal.PaceMonthlyCents)), goal.PaceMonthlyCents > 0);
        // Values may be old, so they are never "lately".
        var what = goal.IsDebt ? "what is owed" : Place(goal);
        var moved = goal is { RecordedValues: true, PaceFrom: not null, PaceTo: not null }
            ? $"From its value on {DayText.Short(goal.PaceFrom)} to the one on {DayText.Short(goal.PaceTo)}, {what} {(goal.PaceMonthlyCents == 0 ? "didn't change" : $"{(up == goal.IsDebt ? "fell" : "grew")} by about {size} a month")}"
            : goal.PaceMonthlyCents == 0 ? $"Lately {what} hasn't changed"
            : goal.IsDebt ? $"Lately what is owed {(up ? "falls" : "grows")} by about {size} a month"
            : $"Lately {Place(goal)} {(up ? "grows" : "falls")} by about {size} a month";
        return goal.Status == GoalStatus.Reached ? $"{moved}." : goal.PaceDate is { } on ? $"{moved}. At that pace it gets there in {Month(on)}." : $"{moved}. That pace doesn't get there within ten years.";
    }

    private static string Place(GoalProgress goal) => IsEnvelope(goal) ? "the envelope" : "the account";

    private static bool IsPast(GoalProgress goal, DateOnly today) => goal.Goal.TargetDate is { } by && by.ToDay() < today;

    private static bool IsToday(GoalProgress goal, DateOnly today) => goal.Goal.TargetDate is { } by && by.ToDay() == today;

    /// <summary>To the dollar above, so that it is enough.</summary>
    public static long Up(long cents) => (cents + 99) / 100 * 100;

    private static string Month(Google.Type.Date date) => date.ToDay().ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}
