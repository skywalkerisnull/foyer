using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Goals;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

/// <summary>The figures were worked out by hand on a calendar. Today is Friday 25 December 2026, in the week of Monday the 21st.</summary>
public sealed class EnvelopePlanTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static EnvelopeInput Envelope(long weekly = 100_00, DateOnly? start = null, long opening = 0, DateOnly? stops = null, params (DateOnly, long)[] later) =>
        new(start ?? new(2026, 11, 2), opening, [(start ?? new(2026, 11, 2), weekly), .. later], [], [], stops);

    [Fact]
    public void Each_later_week_adds_its_amount_and_bills_take_theirs()
    {
        // $150 a week from 11 January. A bill was due on the 20th, one is due with the week of the 4th, and one is after the end.
        var steps = EnvelopePlan.Steps(Envelope(later: (new(2027, 1, 11), 150_00)), 800_00, Today, DayOfWeek.Monday, new(2027, 1, 20),
            [(new(2026, 12, 20), 50_00), (new(2027, 1, 4), 300_00), (new(2027, 1, 14), 25_00), (new(2027, 1, 21), 999_00)]);

        Assert.Equal(
            [(Today, 750_00), (new(2026, 12, 28), 850_00), (new(2027, 1, 4), 650_00), (new(2027, 1, 11), 800_00), (new(2027, 1, 14), 775_00), (new(2027, 1, 18), 925_00)], steps);
    }

    [Fact]
    public void Nothing_is_left_from_the_week_it_stops() => Assert.Equal(
        [(Today, 800_00), (new(2026, 12, 28), 900_00), (new(2027, 1, 4), 0)], EnvelopePlan.Steps(Envelope(stops: new(2027, 1, 4)), 800_00, Today, DayOfWeek.Monday, new(2027, 2, 1), [(new(2027, 1, 5), 10_00)]));

    [Fact]
    public void One_still_to_start_begins_with_what_was_set_aside() => Assert.Equal(
        [(Today, 0), (new(2026, 12, 28), 0), (new(2027, 1, 4), 600_00), (new(2027, 1, 11), 700_00)],
        EnvelopePlan.Steps(Envelope(start: new(2027, 1, 4), opening: 500_00), 0, Today, DayOfWeek.Monday, new(2027, 1, 12), []));

    [Fact]
    public void A_pace_is_over_thirteen_weeks_or_since_it_started()
    {
        // Eight weeks from 2 November to 27 December: 56 days. What it opened with isn't a gain.
        Assert.Equal((800_00, 56), EnvelopePlan.Gained(Envelope(opening: 500_00), 1_300_00, Today, DayOfWeek.Monday));
        // Ends on Sunday 27 December, so it begins at the end of Sunday 27 September.
        Assert.Equal(new DateOnly(2026, 9, 27), EnvelopePlan.PaceFrom(Today, DayOfWeek.Monday));
        // From 1 June to 27 September is 17 weeks, so $1,700 was there then.
        Assert.Equal((1_300_00, 91), EnvelopePlan.Gained(Envelope(start: new(2026, 6, 1)), 3_000_00, Today, DayOfWeek.Monday));
    }

    [Fact]
    public void What_more_a_week_makes_it_counts_the_weeks_from_this_one()
    {
        // The Mondays 21 and 28 December, 4, 11 and 18 January.
        Assert.Equal(20_00, EnvelopePlan.ExtraWeekly(Envelope(), 100_00, Today, new(2027, 1, 20), DayOfWeek.Monday));
        Assert.Equal(20_01, EnvelopePlan.ExtraWeekly(Envelope(), 100_01, Today, new(2027, 1, 24), DayOfWeek.Monday));
        Assert.Equal(100_00, EnvelopePlan.ExtraWeekly(Envelope(), 100_00, Today, new(2026, 12, 27), DayOfWeek.Monday));
        // One that starts on 11 January has two of them.
        Assert.Equal(50_00, EnvelopePlan.ExtraWeekly(Envelope(start: new(2027, 1, 11)), 100_00, Today, new(2027, 1, 20), DayOfWeek.Monday));
        // Not needed, too late, not started by then, and stopped by then.
        Assert.Equal(0, EnvelopePlan.ExtraWeekly(Envelope(), 0, Today, new(2027, 1, 20), DayOfWeek.Monday));
        Assert.Equal(0, EnvelopePlan.ExtraWeekly(Envelope(), 100_00, Today, Today, DayOfWeek.Monday));
        Assert.Equal(0, EnvelopePlan.ExtraWeekly(Envelope(start: new(2027, 2, 1)), 100_00, Today, new(2027, 1, 20), DayOfWeek.Monday));
        Assert.Equal(0, EnvelopePlan.ExtraWeekly(Envelope(stops: new(2027, 1, 18)), 100_00, Today, new(2027, 1, 20), DayOfWeek.Monday));
    }

    [Fact]
    public void With_weeks_from_another_day_each_ones_amount_comes_on_that_day()
    {
        // Weeks start on Sunday, so the envelope's own first one, from Monday 2 November, was a day short.
        Assert.Equal([(Today, 800_00), (new(2026, 12, 27), 900_00), (new(2027, 1, 3), 1_000_00)], EnvelopePlan.Steps(Envelope(), 800_00, Today, DayOfWeek.Sunday, new(2027, 1, 4), []));
        Assert.Equal(new DateOnly(2026, 9, 26), EnvelopePlan.PaceFrom(Today, DayOfWeek.Sunday));
        // From Monday 2 November to Saturday 26 December.
        Assert.Equal((800_00, 55), EnvelopePlan.Gained(Envelope(opening: 500_00), 1_300_00, Today, DayOfWeek.Sunday));
    }

    [Fact]
    public void One_that_starts_in_the_middle_of_a_week_gets_a_part_of_it()
    {
        // Weeks start on Thursday, and it starts on Monday the 28th: three of seven days, with what was set aside. The next week is whole.
        Assert.Equal([(Today, 0), (new(2026, 12, 28), 500_00 + 30_00), (new(2026, 12, 31), 600_00)],
            EnvelopePlan.Steps(Envelope(weekly: 70_00, start: new(2026, 12, 28), opening: 500_00), 0, Today, DayOfWeek.Thursday, new(2027, 1, 6), []));
        // Three days and seven of $70 more a week are $100.
        Assert.Equal(70_00, EnvelopePlan.ExtraWeekly(Envelope(start: new(2026, 12, 28)), 100_00, Today, new(2027, 1, 6), DayOfWeek.Thursday));
    }

    [Fact]
    public void Words_are_about_the_plan_and_the_budget()
    {
        var goal = new GoalProgress
        {
            Goal = new() { EnvelopeId = "e", TargetCents = 1_000_00, TargetDate = On(2027, 6, 30) }, Status = GoalStatus.Behind, ShortCents = 300_00, ExtraWeeklyCents = 11_42, PlanDate = On(2027, 9, 6),
            PaceKnown = true, PaceMonthlyCents = 20_00, NotGivenAJobKnown = true, NotGivenAJobCents = 40_00, Plan = { new GoalPoint { Date = On(2027, 6, 30), AmountCents = 700_00 } },
        };

        Assert.Equal("Your plan is $300 short on 30 Jun 2027. About $12 more a week would make that up. As things are, your plan gets there in September 2027.", GoalText.Outlook(goal, Today));
        Assert.StartsWith("Lately the envelope grows by about $20 a month.", GoalText.Pace(goal), StringComparison.Ordinal);
        Assert.Equal("The joint budget has $40.00 a week that isn't given a job.", GoalText.Spare(goal, "the joint budget"));
        goal.NotGivenAJobCents = 5_00;
        Assert.Contains("only $5.00 a week", GoalText.Spare(goal, "the joint budget"), StringComparison.Ordinal);
        goal.NotGivenAJobCents = -5_00;
        Assert.Contains("$5.00 a week more than comes in", GoalText.Spare(goal, "the joint budget"), StringComparison.Ordinal);
        (goal.EnvelopeStops, goal.ExtraWeeklyCents) = (On(2027, 3, 1), 0);
        Assert.Equal("Its envelope stops on 1 Mar 2027, so nothing is left in it by 30 Jun 2027.", GoalText.Outlook(goal, Today));
        Assert.Equal("", GoalText.Spare(goal, "the joint budget"));
        goal.Status = GoalStatus.Unknown;
        Assert.Equal("Stopped", GoalText.Status(goal, Today));

        static Google.Type.Date On(int year, int month, int day) => new() { Year = year, Month = month, Day = day };
    }

    [Fact]
    public void An_envelope_fills_the_first_goal_it_hasnt_reached()
    {
        Goal[] goals = [new() { Name = "One", TargetCents = 100_00 }, new() { Name = "Two", TargetCents = 200_00 }];
        Assert.Equal(["One", "Two", "Two", null], new[] { 99_99L, 100_00, 299_99, 300_00 }.Select(left => GoalText.Filling(goals, left)?.Name));
    }
}
