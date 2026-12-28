using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>Which days the plan opens on: days that move along with today, or this week.</summary>
public enum PlanRange
{
    Rolling,
    Week,
    Fortnight,
}

/// <summary>The plan's ranges, and which one to show. Each device remembers its own, like the theme. Pure.</summary>
public static class PlanRanges
{
    /// <summary>The cookie that remembers the range, like <c>mise-theme</c>.</summary>
    public const string CookieName = "mise-plan-range";

    public static readonly IReadOnlyList<(PlanRange Range, string Name, string Text)> All =
        [(PlanRange.Rolling, "rolling", "Rolling week"), (PlanRange.Week, "week", "This week"), (PlanRange.Fortnight, "fortnight", "Two weeks")];

    public static string Name(PlanRange range) => All.First(r => r.Range == range).Name;

    /// <summary>The range named in the form or the setting, else a rolling week.</summary>
    public static PlanRange Parse(string? text) => All.Where(r => r.Name == text).Select(r => r.Range).FirstOrDefault(PlanRange.Rolling);

    /// <summary>What this screen remembers, else what the person or the home chose.</summary>
    public static PlanRange For(HttpContext http) => Parse(http.RequestServices.GetRequiredService<ISettings>().Get(MiseSettings.PlanRange, http));

    /// <summary>The first and last day shown: a rolling week's days (today among them, however few), fourteen in two weeks, today's own week otherwise.</summary>
    public static (DateOnly From, DateOnly To) Window(PlanRange range, DateOnly today, PlanWays ways)
    {
        var from = today.AddDays(-ways.DaysBack);
        var start = Weeks.StartOf(today, ways.WeekStarts);
        return range switch
        {
            PlanRange.Rolling => (from, from.AddDays(Math.Max(ways.DaysShown - 1, ways.DaysBack))),
            PlanRange.Fortnight => (from, from.AddDays(13)),
            _ => (from > start ? from : start, start.AddDays(6)),
        };
    }

    /// <summary>The first days of the weeks <paramref name="range"/> reaches into.</summary>
    public static IReadOnlyList<DateOnly> WeeksOf(PlanRange range, DateOnly today, PlanWays ways)
    {
        var (from, to) = Window(range, today, ways);
        var weeks = new List<DateOnly>();
        for (var week = Weeks.StartOf(from, ways.WeekStarts); week <= to; week = week.AddDays(7)) weeks.Add(week);
        return weeks;
    }
}
