namespace Mise.Server.Plans;

/// <summary>
/// What becomes of every shopping list when weeks start on another day. A list that's begun is never cut or joined to another, since its ticks and what was sent to
/// Coles are for all of it: it keeps its meals and moves to the new week that has most of its days, at most three days either way. Any other meal goes to its date's week. Pure.
/// </summary>
public static class WeekChange
{
    /// <param name="List">The first day of the week whose list buys for it.</param>
    /// <param name="Counts">It's planned and isn't a dish, so it's one of the meals a person would count.</param>
    public sealed record Meal(Guid Id, DateOnly Date, DateOnly List, bool Counts = true);

    /// <summary>When something on a list was first and last ticked, sent or marked shopped.</summary>
    public sealed record Used(DateTimeOffset First, DateTimeOffset Last);

    /// <summary>Which list a meal was on and which it was given.</summary>
    public sealed record Moved(Guid Id, DateOnly Date, DateOnly Before, DateOnly Given);

    public sealed record Last(DayOfWeek Was, DateTimeOffset At, IReadOnlyDictionary<Guid, Moved> Meals);

    /// <summary>How many days every list moves by: to the new week the middle of its own is in. The same for all of them, so no two meet, and the same the other way going back.</summary>
    public static int Shift(DayOfWeek from, DayOfWeek to) => ((int)to - (int)from + 10) % 7 - 3;

    public static IReadOnlyList<Moved> Work(IEnumerable<Meal> meals, IReadOnlyDictionary<DateOnly, Used> begun, DayOfWeek from, DayOfWeek to, Last? last)
    {
        var shift = Shift(from, to);
        var back = last?.Was == to ? last : null;
        return [.. meals.Select(m => new Moved(m.Id, m.Date, m.List, Given(m)))];

        DateOnly Given(Meal m)
        {
            var used = begun.GetValueOrDefault(m.List);
            // Going back, a meal goes to the list it was on, unless this one has been used since: it may have been bought with it.
            if (back?.Meals.GetValueOrDefault(m.Id) is { } kept && kept.Given == m.List && kept.Date == m.Date && !(used?.Last >= back.At)) return kept.Before;
            return used is null ? Weeks.StartOf(m.Date, to) : m.List.AddDays(shift);
        }
    }

    /// <summary>The last day a list is this week's or a later one's, by its dates now or by those it would get.</summary>
    public static DateOnly Until(DateOnly list, int shift) => list.AddDays(6 + Math.Max(shift, 0));

    /// <summary>
    /// A list begun before the last change that is, or would become, this week's or a later one's. Each change moves a list the shorter way, so another could leave it as much as a
    /// week from its meals, or put an old one among this week's: until it's over, the only change is back.
    /// </summary>
    public static DateOnly? InTheWay(IReadOnlyDictionary<DateOnly, Used> begun, DayOfWeek from, DayOfWeek to, Last? last, DateOnly today) =>
        last is null || last.Was == to ? null : begun.Where(b => Until(b.Key, Shift(from, to)) >= today && b.Value.First < last.At).Select(b => (DateOnly?)b.Key).Max();
}
