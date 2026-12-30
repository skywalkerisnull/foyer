using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>Expected values are printed by docs/prospera/superpowers/plans/2026-12-26-budget-figures.py or worked out by hand.</summary>
public class EnvelopeLedgerTests
{
    private static readonly DateOnly Start = new(2026, 11, 2);
    private static readonly DateOnly Today = new(2026, 12, 25);

    /// <summary>What was spent on Eating out in the spec's example, by days after 2 November.</summary>
    private static readonly (DateOnly, long)[] EatingOutSpending =
    [
        (Start.AddDays(4), 7250), (Start.AddDays(10), 4400), (Start.AddDays(12), 6000), (Start.AddDays(19), 8840), (Start.AddDays(25), 6100),
        (Start.AddDays(32), 9630), (Start.AddDays(38), 3875), (Start.AddDays(40), 8000), (Start.AddDays(46), 8320), (Start.AddDays(50), 3460), (Start.AddDays(52), 10800),
    ];

    private static EnvelopeInput EatingOut => new(Start, 0, [(Start, 9000)], EatingOutSpending, [(Today, 5000)], null);

    private static EnvelopeFigures Week(EnvelopeInput e, DateOnly monday, DateOnly? asAt = null) => EnvelopeLedger.Figures(e, monday, monday.AddDays(6), asAt ?? Today);

    [Theory]
    [InlineData("2026-11-02", 0, 7250, 0, 1750)]
    [InlineData("2026-11-09", 1750, 10400, 0, 350)]
    [InlineData("2026-11-16", 350, 8840, 0, 510)]
    [InlineData("2026-11-23", 510, 6100, 0, 3410)]
    [InlineData("2026-11-30", 3410, 9630, 0, 2780)]
    [InlineData("2026-12-07", 2780, 11875, 0, -95)]
    [InlineData("2026-12-14", -95, 8320, 0, 585)]
    [InlineData("2026-12-21", 585, 14260, 5000, 325)]
    public void Weeks_roll_over_both_ways(string monday, long carried, long spent, long moved, long left) =>
        Assert.Equal(new EnvelopeFigures(carried, 9000, spent, moved, left), Week(EatingOut, DateOnly.Parse(monday)));

    [Fact]
    public void December_is_the_same_record_by_month() =>
        Assert.Equal(new EnvelopeFigures(4695, 39857, 44085, 5000, 5467), EnvelopeLedger.Figures(EatingOut, new(2026, 12, 1), new(2026, 12, 31), Today));

    [Theory]
    [InlineData(9000, 5142)]
    [InlineData(28000, 16000)]
    [InlineData(10189, 5822)]
    [InlineData(10000, 5714)]
    public void The_month_leaves_the_weeks_left_and_the_days_after_it(long weekly, long after)
    {
        var e = EatingOut with { Amounts = [(Start, weekly)] };
        Assert.Equal(after, EnvelopeLedger.Figures(e, new(2026, 12, 1), new(2026, 12, 31), Today).LeftCents - Week(e, new(2026, 12, 21)).LeftCents);
    }

    /// <summary>
    /// For any day: the month's Left less the week's is the day parts between them. The difference is added up here a day at a
    /// time, with an amount that changes mid-month and an archive.
    /// </summary>
    [Fact]
    public void Week_and_month_agree_on_every_day()
    {
        var change = new DateOnly(2026, 12, 14);
        var archive = new DateOnly(2027, 1, 18);
        var e = new EnvelopeInput(Start, 1234, [(Start, 9001), (change, 777)], EatingOutSpending, [(Today, 5000), (new(2027, 1, 20), -300)], archive);
        for (var day = Start; day < new DateOnly(2027, 3, 1); day = day.AddDays(1))
        {
            var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
            var first = new DateOnly(day.Year, day.Month, 1);
            var last = first.AddMonths(1).AddDays(-1);
            long between = 0;
            for (var d = monday.AddDays(7); d <= last; d = d.AddDays(1)) between += Part(d);
            // A week that runs into the next month has more days than the month does.
            for (var d = last.AddDays(1); d <= monday.AddDays(6); d = d.AddDays(1)) between -= Part(d);

            Assert.Equal(between, EnvelopeLedger.Figures(e, first, last, day).LeftCents - Week(e, monday, day).LeftCents);
        }

        long Part(DateOnly d)
        {
            if (d >= archive) return 0;
            long weekly = d >= change ? 777 : 9001;
            var k = ((int)d.DayOfWeek + 6) % 7;
            return weekly * (k + 1) / 7 - weekly * k / 7;
        }
    }

    [Fact]
    public void What_was_recorded_adds_up_a_day_at_a_time()
    {
        Assert.Equal(0, EnvelopeLedger.Recorded(EatingOut, Start.AddDays(-1)));
        Assert.Equal(1285, EnvelopeLedger.Recorded(EatingOut, Start));
        Assert.Equal(-95, EnvelopeLedger.Recorded(EatingOut, new(2026, 12, 13)));
        Assert.Equal(4695, EnvelopeLedger.Recorded(EatingOut, new(2026, 11, 30)));
    }

    [Fact]
    public void An_opening_amount_is_carried_into_the_first_week()
    {
        // Bills: 148000 + 7 × 10189 − 8900 − 54820 − 8900.
        var bills = new EnvelopeInput(Start, 148000, [(Start, 10189)], [(new(2026, 11, 12), 8900), (new(2026, 12, 3), 54820), (new(2026, 12, 12), 8900)], [], null);

        Assert.Equal(new EnvelopeFigures(148000, 10189, 0, 0, 158189), Week(bills, Start));
        Assert.Equal(new EnvelopeFigures(146703, 10189, 0, 0, 156892), Week(bills, new(2026, 12, 21)));
        Assert.Equal(new EnvelopeFigures(181311, 45123, 63720, 0, 162714), EnvelopeLedger.Figures(bills, new(2026, 12, 1), new(2026, 12, 31), Today));
    }

    [Fact]
    public void A_new_amount_leaves_earlier_weeks_alone()
    {
        var changed = EatingOut with { Amounts = [(Start, 9000), (new(2026, 12, 14), 12000)] };

        Assert.Equal(Week(EatingOut, new(2026, 12, 7)), Week(changed, new(2026, 12, 7)));
        Assert.Equal(new EnvelopeFigures(-95, 12000, 8320, 0, 3585), Week(changed, new(2026, 12, 14)));
        // 1 to 13 December at 9000 is 7715 + 9000; 14 to 27 at 12000 is 24000; 28 to 31 is floor(12000 × 4 ÷ 7) = 6857.
        Assert.Equal(47572, EnvelopeLedger.Figures(changed, new(2026, 12, 1), new(2026, 12, 31), Today).BudgetCents);
    }

    [Fact]
    public void An_archived_envelope_gets_nothing_more_and_releases_what_it_held()
    {
        var archived = EatingOut with { Moves = [], ArchivedFrom = new(2026, 12, 7) };

        Assert.Equal(Week(EatingOut, new(2026, 11, 30)), Week(archived, new(2026, 11, 30)));
        // 2780 was left at the end of 6 December, and goes out as the archive week begins.
        Assert.Equal(new EnvelopeFigures(2780, 0, 0, -2780, 0), Week(archived with { Spending = EatingOutSpending[..6] }, new(2026, 12, 7)));
        Assert.Equal(new EnvelopeFigures(0, 0, 0, 0, 0), Week(archived with { Spending = EatingOutSpending[..6] }, new(2026, 12, 14)));
    }

    [Fact]
    public void An_archive_still_to_come_releases_nothing_yet() =>
        Assert.Equal(new EnvelopeFigures(4695, 34715, 44085, 5000, 325), EnvelopeLedger.Figures(
            EatingOut with { ArchivedFrom = new(2026, 12, 28) }, new(2026, 12, 1), new(2026, 12, 31), Today));

    [Fact]
    public void Later_spending_waits_for_its_day()
    {
        var figures = Week(EatingOut, new(2026, 12, 21), new(2026, 12, 23));

        Assert.Equal(new EnvelopeFigures(585, 9000, 3460, 0, 6125), figures);
    }

    [Fact]
    public void Shortfall_is_the_largest_and_names_the_day_it_is_for()
    {
        (DateOnly, long)[] bills = [(new(2027, 1, 12), 8900), (new(2027, 1, 14), 215000)];

        Assert.Equal((36441, new DateOnly(2027, 1, 14)), EnvelopeLedger.Shortfall(156892, _ => 10189, Today, DayOfWeek.Monday, bills));
        Assert.Null(EnvelopeLedger.Shortfall(156892, _ => 25000, Today, DayOfWeek.Monday, bills));
        Assert.Null(EnvelopeLedger.Shortfall(0, _ => 0, Today, DayOfWeek.Monday, []));
    }

    [Fact]
    public void Shortfall_counts_mondays_after_today_up_to_the_due_date()
    {
        // From Friday 25 December: none to Sunday the 27th, one to Monday the 28th.
        Assert.Equal((100, new DateOnly(2026, 12, 27)), EnvelopeLedger.Shortfall(0, _ => 100, Today, DayOfWeek.Monday, [(new(2026, 12, 27), 100)]));
        Assert.Null(EnvelopeLedger.Shortfall(0, _ => 100, Today, DayOfWeek.Monday, [(new(2026, 12, 28), 100)]));
        // Today is a Monday: its amount is already in what is left.
        Assert.Equal((100, new DateOnly(2026, 12, 28)), EnvelopeLedger.Shortfall(0, _ => 100, new(2026, 12, 28), DayOfWeek.Monday, [(new(2026, 12, 28), 100)]));
        // Late: due before today, and still owed.
        Assert.Equal((40, new DateOnly(2026, 12, 20)), EnvelopeLedger.Shortfall(60, _ => 100, Today, DayOfWeek.Monday, [(new(2026, 12, 20), 100)]));
    }

    [Fact]
    public void Bills_due_on_one_day_are_needed_together() =>
        Assert.Equal((150, new DateOnly(2026, 12, 26)), EnvelopeLedger.Shortfall(50, _ => 0, Today, DayOfWeek.Monday, [(new(2026, 12, 26), 100), (new(2026, 12, 26), 100)]));

    [Fact]
    public void Shortfall_counts_a_weeks_amount_on_the_day_weeks_start_on()
    {
        // Weeks start on Sunday: one to Sunday the 27th.
        Assert.Null(EnvelopeLedger.Shortfall(0, _ => 100, Today, DayOfWeek.Sunday, [(new(2026, 12, 27), 100)]));
        Assert.Equal((100, new DateOnly(2026, 12, 26)), EnvelopeLedger.Shortfall(0, _ => 100, Today, DayOfWeek.Sunday, [(new(2026, 12, 26), 100)]));
    }

    /// <summary>
    /// The rule that lets the home choose another day at any time: nothing an envelope held at the end of any day has anything to do with where weeks are cut, and each week goes on from
    /// what the one before it left, for every day there is.
    /// </summary>
    [Fact, Setting("prospera.week_starts")]
    public void Wherever_weeks_are_cut_what_is_held_on_each_day_is_the_same()
    {
        // Amounts from a Monday, a Thursday, the Monday inside that week, and a Saturday; it stops on a Tuesday.
        var e = EatingOut with
        {
            OpeningCents = 1234, ArchivedFrom = new(2026, 12, 22), Amounts = [(Start, 9000), (new(2026, 11, 19), 10189), (new(2026, 11, 23), 777), (new(2026, 12, 12), 12001)],
            Moves = [(new(2026, 11, 25), 5000), (new(2026, 12, 13), -100)],
        };
        var last = new DateOnly(2026, 12, 31);
        foreach (var starts in Enum.GetValues<DayOfWeek>())
        {
            var before = e.OpeningCents;
            for (var week = BudgetCalendar.WeekStart(Start, starts); week <= last; week = week.AddDays(7))
            {
                var figures = Week(e, week, last);
                Assert.Equal(before, figures.CarriedInCents);
                Assert.Equal(EnvelopeLedger.Recorded(e, week.AddDays(6)), figures.LeftCents);
                Assert.Equal(EnvelopeLedger.AmountOfWeek(e, week), figures.BudgetCents);
                before = figures.LeftCents;
            }
        }
    }

    [Fact]
    public void A_week_that_an_amount_begins_inside_has_some_days_of_each()
    {
        // $70 a week to Wednesday the 23rd, and $140 from Thursday the 24th. The week is Monday's.
        var e = new EnvelopeInput(Start, 0, [(Start, 70_00), (new(2026, 12, 24), 140_00)], [], [], null);
        Assert.Equal(3 * 10_00 + 4 * 20_00, EnvelopeLedger.AmountOfWeek(e, new(2026, 12, 21)));
        Assert.Equal(140_00, EnvelopeLedger.AmountOfWeek(e, new(2026, 12, 24)));
        // One that starts then has its own days alone.
        Assert.Equal(4 * 10_00, EnvelopeLedger.AmountOfWeek(new(new(2026, 12, 24), 0, [(new(2026, 12, 24), 70_00)], [], [], null), new(2026, 12, 21)));
    }
}
