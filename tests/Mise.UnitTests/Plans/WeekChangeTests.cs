using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;
using Mise.Server.Web;

namespace Mise.UnitTests.Plans;

/// <summary>Weeks starting on another day (ADR-0019, step 9): what becomes of the lists and the meals on them.</summary>
public class WeekChangeTests
{
    private const DayOfWeek Sat = DayOfWeek.Saturday, Mon = DayOfWeek.Monday, Wed = DayOfWeek.Wednesday;
    private static readonly DateOnly Saturday = new(2026, 12, 26);
    private static readonly DateTimeOffset Then = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero), Change = Then.AddDays(1), Since = Then.AddDays(2);

    public static TheoryData<DayOfWeek, DayOfWeek> Pairs()
    {
        var pairs = new TheoryData<DayOfWeek, DayOfWeek>();
        foreach (var from in Enum.GetValues<DayOfWeek>()) foreach (var to in Enum.GetValues<DayOfWeek>().Where(d => d != from)) pairs.Add(from, to);
        return pairs;
    }

    [Theory, MemberData(nameof(Pairs))]
    public void A_list_moves_to_the_week_with_most_of_its_days_and_back(DayOfWeek from, DayOfWeek to)
    {
        var shift = WeekChange.Shift(from, to);
        Assert.InRange(shift, -3, 3);
        Assert.Equal(-shift, WeekChange.Shift(to, from));
        var start = Weeks.StartOf(Saturday, from);
        Assert.Equal(to, start.AddDays(shift).DayOfWeek);
        // What a form left open names still finds its list.
        Assert.Equal(start.AddDays(shift), Weeks.StartOf(Weeks.Middle(start), to));
    }

    /// <summary>A year of meals, every third list begun, with those that aren't where their date says: moved after shopping, or on a list whose day is no week's first.</summary>
    [Theory, MemberData(nameof(Pairs))]
    public void There_and_back_every_meal_is_on_the_list_it_was(DayOfWeek from, DayOfWeek to)
    {
        var first = Weeks.StartOf(Saturday.AddDays(-364), from);
        var meals = Enumerable.Range(0, 400).Select(i => first.AddDays(i)).Select((d, i) => new WeekChange.Meal(Guid.NewGuid(), d, Weeks.StartOf(d, from).AddDays(i % 11 == 0 ? -7 : i % 37 == 0 ? 2 : 0))).ToList();
        var begun = meals.Select(m => m.List).Distinct().Where((_, i) => i % 3 == 0).ToDictionary(l => l, _ => new WeekChange.Used(Then, Then));
        var shift = WeekChange.Shift(from, to);

        var there = WeekChange.Work(meals, begun, from, to, null);
        Assert.Equal(meals.Select(m => m.Id), there.Select(m => m.Id));
        foreach (var m in there) Assert.Equal(begun.ContainsKey(m.Before) ? m.Before.AddDays(shift) : Weeks.StartOf(m.Date, to), m.Given);

        var moved = begun.ToDictionary(b => b.Key.AddDays(shift), b => b.Value);
        Assert.Equal(begun.Count, moved.Count);
        var back = WeekChange.Work(there.Select(m => new WeekChange.Meal(m.Id, m.Date, m.Given)), moved, to, from, new(from, Change, there.ToDictionary(m => m.Id)));
        Assert.Equal(meals.Select(m => m.List), back.Select(m => m.Given));
    }

    [Fact]
    public void Going_back_a_meal_stays_with_a_list_used_since_and_one_changed_since_goes_by_its_date()
    {
        // Saturday 2 January was next week's; from Monday it's this one's.
        Guid saturdays = Guid.NewGuid(), moved = Guid.NewGuid(), added = Guid.NewGuid();
        var next = Saturday.AddDays(7);
        var there = WeekChange.Work([new(saturdays, next, next), new(moved, next.AddDays(1), next)], new Dictionary<DateOnly, WeekChange.Used>(), Sat, Mon, null);
        Assert.All(there, m => Assert.Equal(new DateOnly(2026, 12, 28), m.Given));

        var monday = new DateOnly(2026, 12, 28);
        WeekChange.Meal[] now = [new(saturdays, next, monday), new(moved, new DateOnly(2027, 1, 1), monday), new(added, next, monday)];
        var last = new WeekChange.Last(Sat, Change, there.ToDictionary(m => m.Id));
        Assert.Equal([next, Saturday, next], WeekChange.Work(now, new Dictionary<DateOnly, WeekChange.Used>(), Mon, Sat, last).Select(m => m.Given));
        // Bought with that list, so all of it stays together.
        var used = new Dictionary<DateOnly, WeekChange.Used> { [monday] = new(Since, Since) };
        Assert.Equal([Saturday, Saturday, Saturday], WeekChange.Work(now, used, Mon, Sat, last).Select(m => m.Given));
    }

    [Fact]
    public void While_a_list_begun_before_it_goes_on_the_only_change_is_back()
    {
        var monday = new DateOnly(2026, 12, 28);
        var last = new WeekChange.Last(Sat, Change, new Dictionary<Guid, WeekChange.Moved>());
        var before = new Dictionary<DateOnly, WeekChange.Used> { [monday] = new(Then, Since) };
        Assert.Equal(monday, WeekChange.InTheWay(before, Mon, Wed, last, monday.AddDays(8)));
        Assert.Null(WeekChange.InTheWay(before, Mon, Sat, last, monday));
        Assert.Null(WeekChange.InTheWay(before, Mon, Wed, last, monday.AddDays(9)));
        Assert.Null(WeekChange.InTheWay(before, Mon, Wed, null, monday));
        Assert.Null(WeekChange.InTheWay(new Dictionary<DateOnly, WeekChange.Used> { [monday] = new(Since, Since) }, Mon, Wed, last, monday));
    }

    /// <summary>Last week's shopped list (19 to 25 December) would be 22 to 28 once weeks start on Tuesday, and then 25 to 31, with this week's meals joining it.</summary>
    [Fact]
    public void Two_changes_never_make_last_weeks_list_this_weeks()
    {
        const DayOfWeek tue = DayOfWeek.Tuesday, fri = DayOfWeek.Friday;
        DateOnly today = new(2026, 12, 29), old = new(2026, 12, 19);
        var shopped = new WeekChange.Used(Then.AddDays(-5), Then.AddDays(-5));
        Assert.Null(WeekChange.InTheWay(new Dictionary<DateOnly, WeekChange.Used> { [old] = shopped }, Sat, tue, null, today));

        var moved = old.AddDays(WeekChange.Shift(Sat, tue));
        Assert.Equal(new DateOnly(2026, 12, 22), moved);
        // On the 27th or 28th that first change would already make it this week's, so the page tells of it.
        Assert.Equal(new DateOnly(2026, 12, 28), WeekChange.Until(old, WeekChange.Shift(Sat, tue)));
        var begun = new Dictionary<DateOnly, WeekChange.Used> { [moved] = shopped };
        var last = new WeekChange.Last(Sat, Change, new Dictionary<Guid, WeekChange.Moved>());
        Assert.Equal(moved, WeekChange.InTheWay(begun, tue, fri, last, today));
        Assert.Null(WeekChange.InTheWay(begun, tue, Sat, last, today));
        // Put back, it's still a second change, but for the one it undid.
        var back = new Dictionary<DateOnly, WeekChange.Used> { [old] = shopped };
        var putBack = new WeekChange.Last(tue, Change, new Dictionary<Guid, WeekChange.Moved>());
        Assert.Null(WeekChange.InTheWay(back, Sat, tue, putBack, old.AddDays(8)));
        Assert.Equal(old, WeekChange.InTheWay(back, Sat, Mon, putBack, old.AddDays(8)));
        Assert.Null(WeekChange.InTheWay(back, Sat, Mon, putBack, old.AddDays(9)));
    }

    [Fact]
    public void What_will_happen_is_said_in_the_homes_own_weeks()
    {
        var preview = new PreviewWeekStartResponse
        {
            Starts = "Monday", Now = "Saturday", MealsMoving = 9, MealsJoining = 1,
            Begun = { new BegunList { WeekStart = "2026-12-26", Becomes = "2026-12-28", Ticks = 14, PacksSent = 23, Shopped = true } },
        };
        Assert.Equal([
            "Your week will be Monday to Sunday.",
            "The list for Sat 26 December – Fri 1 January has been begun, so it keeps its meals, even any outside its new dates, with 14 ticks, the 23 packs sent to Coles and its “shopped” mark. It becomes Mon 28 December – Sun 3 January.",
            "9 planned meals go to the list for the week of their dates.",
            "1 of them goes to a list that has been begun, so look at it afterwards: there may be more to buy.",
            "Past weeks change too. No meal changes its day.",
            "You can put it back.",
        ], WeekStartText.Lines(preview));
        Assert.Equal(4, WeekStartText.Lines(new() { Starts = "Sunday", MealsMoving = 1, PutsBack = true }).Count);
    }

    /// <summary>Every page goes by the home's day.</summary>
    [Fact, Setting("mise.week_starts")]
    public void The_plan_goes_by_the_homes_day()
    {
        var ways = PlanWays.For(Asking.With(new Chosen(), Mon));
        Assert.Equal(Mon, ways.WeekStarts);
        var sunday = new DateOnly(2026, 12, 27);
        Assert.Equal([new DateOnly(2026, 12, 21)], PlanRanges.WeeksOf(PlanRange.Week, sunday, ways));
        Assert.Equal((sunday.AddDays(-2), sunday), PlanRanges.Window(PlanRange.Week, sunday, ways));
        Assert.Equal(new DateOnly(2026, 12, 28), BulkDays.Clamp(new(2027, 1, 3), new(2026, 12, 21), 3));
    }
}
