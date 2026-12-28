using System.Security.Claims;

namespace Foyer;

/// <summary>
/// Which day weeks start on, for showing a week or a month. It can change while Foyer runs, so it's asked for each time. A part whose own weeks are something else, a shop on
/// Saturdays or a budget's, keeps its own rule: never store anything by this one.
/// </summary>
public interface IWeeks
{
    /// <summary>The household's (<c>Home:WeekStarts</c>, Monday to begin with).</summary>
    DayOfWeek Home { get; }

    /// <summary>For a page someone is looking at: what they chose for themselves, else the household's.</summary>
    Task<DayOfWeek> OfAsync(ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>The first day of the week a day is in.</summary>
    static DateOnly StartOf(DateOnly day, DayOfWeek starts) => day.AddDays(-(((int)day.DayOfWeek - (int)starts + 7) % 7));
}
