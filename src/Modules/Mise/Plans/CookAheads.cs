using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Server.Data;

namespace Mise.Server.Plans;

/// <summary>
/// Cooking a meal ahead of the day it's eaten (ADR-0019). Its day is kept with the meal; everything else is worked out from that. Pure.
/// </summary>
public static class CookAheads
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    public const string NothingToCook = "There's nothing to cook for that one.";
    public const string OnlyFreezer = "That's cooked just for the freezer: move it to the day you'll cook it.";
    public const string SayOfMeal = "It's cooked with the meal it's part of: say it of that.";

    /// <summary>Why a meal eaten on <paramref name="eaten"/> can't be cooked on <paramref name="cook"/>; null when it can.</summary>
    /// <param name="keeps">How many days the fridge keeps food.</param>
    public static string? Problem(DateOnly cook, DateOnly eaten, DateOnly today, int keeps) =>
        cook >= eaten ? "Choose a day before the meal's."
        : cook < today ? "That day's gone by."
        : eaten.DayNumber - cook.DayNumber > keeps ? $"That's too long before {eaten.ToString("dddd", Au)}. {Keeps(keeps)}"
        : null;

    /// <summary>Why the days stop where they do, and what to do instead.</summary>
    public static string Keeps(int keeps) => $"Kept in the fridge for up to {(keeps == 1 ? "a day" : $"{keeps} days")}; cook it for the freezer to go earlier.";

    /// <summary>Why its leftovers on <paramref name="leftovers"/> stop it being cooked on <paramref name="cook"/>; null when they don't.</summary>
    /// <param name="latest">How many days after cooking leftovers may be.</param>
    public static string? LeftoversProblem(DateOnly cook, IEnumerable<DateOnly> leftovers, int latest)
    {
        foreach (var day in leftovers.Order())
        {
            if (day <= cook) return $"Its leftovers are on {day.ToString("dddd", Au)}, and they come after it's cooked. Move those first.";
            if (day.DayNumber - cook.DayNumber > latest)
                return $"Its leftovers on {day.ToString("dddd", Au)} would be {day.DayNumber - cook.DayNumber} days after it's cooked, and {(latest == 1 ? "a day" : $"{latest} days")} is the most. Cook it later, or take those off first.";
        }

        return null;
    }

    /// <summary>The days a meal eaten on <paramref name="eaten"/> can be cooked on, soonest first.</summary>
    /// <param name="lastLeftovers">The last day its leftovers are on, if it has any.</param>
    public static IReadOnlyList<DateOnly> Days(DateOnly eaten, DateOnly today, int keeps, int latest, DateOnly? lastLeftovers = null)
    {
        var first = eaten.AddDays(-keeps);
        if (lastLeftovers?.AddDays(-latest) is { } tied && tied > first) first = tied;
        if (first < today) first = today;
        return first >= eaten ? [] : [.. Enumerable.Range(0, eaten.DayNumber - first.DayNumber).Select(first.AddDays)];
    }

    /// <summary>Why <see cref="Days"/> starts where it does, in a line; null when it's only that the days before have gone by.</summary>
    public static string? WhyNotSooner(DateOnly eaten, DateOnly today, int keeps, int latest, DateOnly? lastLeftovers = null)
    {
        var fridge = eaten.AddDays(-keeps);
        if (lastLeftovers is { } last && last.AddDays(-latest) is var tied && tied > fridge)
            return tied <= today ? null : $"Leftovers are eaten within {(latest == 1 ? "a day" : $"{latest} days")} of cooking, and the last are on {last.ToString("dddd", Au)}.";
        return fridge <= today ? null : Keeps(keeps);
    }

    /// <summary>
    /// The day it's cooked once its meal is on <paramref name="newDate"/>: the same one while that still does, else the day before, else (null) on the day itself.
    /// One that's been cooked was cooked when it was, unless it's now eaten that day.
    /// </summary>
    public static DateOnly? AfterMove(DateOnly? cook, DateOnly newDate, bool cooked, DateOnly today, int keeps)
    {
        if (cook is not { } on) return null;
        if (cooked) return on < newDate ? on : null;
        if (Problem(on, newDate, today, keeps) is null) return on;
        var before = newDate.AddDays(-1);
        return before >= today ? before : null;
    }

    /// <summary>
    /// The day to remember for a meal just cooked: none when that's the day it's eaten, or so long before that nobody can mean it.
    /// </summary>
    public static DateOnly? ReallyCooked(DateOnly eaten, DateOnly today) =>
        today < eaten && eaten.DayNumber - today.DayNumber <= LeftoversRules.MaxDays ? today : null;

    /// <summary>Why this meal can't be cooked ahead whatever the day; null when it can. <paramref name="cooks"/>: it has a recipe to cook.</summary>
    public static string? Refusal(MealEntryEntity meal, bool cooks) =>
        meal.WithEntryId is not null ? SayOfMeal
        : (MealEntryStatus)meal.Status == MealEntryStatus.Skipped ? "That meal was skipped."
        : (MealEntryStatus)meal.Status != MealEntryStatus.Planned ? "Pick an option before saying when to cook it."
        : meal.Cooked ? "That meal is already cooked."
        : meal.FreezerCook ? OnlyFreezer
        : cooks ? null : NothingToCook;
}
