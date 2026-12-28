namespace Foyer;

/// <summary>
/// Which day the household's weeks start on, for showing a week or a month. It's a setting (<c>Home:WeekStarts</c>, Monday to begin with) and can change while Foyer runs, so
/// it's asked for each time. A part whose own weeks are something else, a shop on Saturdays or a budget's, keeps its own rule: never store anything by this one.
/// </summary>
public interface IWeeks
{
    DayOfWeek Starts { get; }

    /// <summary>The first day of the week a day is in.</summary>
    DateOnly StartOf(DateOnly day) => StartOf(day, Starts);

    static DateOnly StartOf(DateOnly day, DayOfWeek starts) => day.AddDays(-(((int)day.DayOfWeek - (int)starts + 7) % 7));
}
