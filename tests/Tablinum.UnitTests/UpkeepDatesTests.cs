using System.Globalization;
using Tablinum.Upkeep;

namespace Tablinum.UnitTests;

public class UpkeepDatesTests
{
    private static readonly int Early = TablinumSettings.EarlyCounts.Usually();

    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(1, "2026-12-27", "2027-01-03")]
    [InlineData(6, "2026-12-27", "2027-02-07")]
    [InlineData(1, "2028-02-26", "2028-03-04")] // over a leap day
    public void Weeks_count_from_the_day_it_was_done(int weeks, string done, string next) => Assert.Equal(D(next), UpkeepDates.Next(new Rhythm.Weeks(weeks), D(done), D("2026-01-01"), Early));

    [Theory]
    [InlineData(3, "2026-12-27", "2027-03-27")]
    [InlineData(1, "2027-01-31", "2027-02-28")]
    [InlineData(1, "2028-01-31", "2028-02-29")]
    [InlineData(1, "2028-02-29", "2028-03-29")] // not pulled back to the end of the month
    [InlineData(12, "2028-02-29", "2029-02-28")]
    [InlineData(48, "2028-02-29", "2032-02-29")]
    [InlineData(6, "2026-08-31", "2027-02-28")]
    [InlineData(3, "2026-11-30", "2027-02-28")]
    public void Months_end_when_the_month_does(int months, string done, string next) => Assert.Equal(D(next), UpkeepDates.Next(new Rhythm.Months(months), D(done), D(done), Early));

    [Theory]
    [InlineData("2026-09-10", "2026-12-10")] // three weeks early
    [InlineData("2026-10-01", "2027-01-01")]
    [InlineData("2026-12-24", "2027-03-24")] // nearly three months late
    public void Counted_from_the_day_done_whenever_it_was_due(string done, string next) => Assert.Equal(D(next), UpkeepDates.Next(new Rhythm.Months(3), D(done), D("2026-10-01"), Early));

    [Theory]
    [InlineData("2026-10-01", "2027-10-01")]
    [InlineData("2026-09-15", "2027-10-01")] // early: this year's is done
    [InlineData("2026-03-15", "2027-10-01")] // very early, but it was this year's that was said to be done
    [InlineData("2026-11-10", "2027-10-01")] // late
    [InlineData("2027-01-20", "2027-10-01")] // late, over the new year
    [InlineData("2027-07-01", "2027-10-01")] // nine months late: still three to go
    [InlineData("2027-08-01", "2027-10-01")] // sixty-one days before the next
    [InlineData("2027-08-02", "2028-10-01")] // sixty: that's the next one's done
    [InlineData("2027-09-28", "2028-10-01")]
    public void A_day_of_the_year_stays_put(string done, string next) => Assert.Equal(D(next), UpkeepDates.Next(new Rhythm.Yearly(10, 1), D(done), D("2026-10-01"), Early));

    [Theory]
    [InlineData("2028-02-29", "2029-02-28")]
    [InlineData("2027-02-28", "2028-02-29")]
    public void The_last_of_february(string due, string next) => Assert.Equal(D(next), UpkeepDates.Next(new Rhythm.Yearly(2, 29), D(due), D(due), Early));

    [Fact]
    public void New_years_eve_and_new_years_day()
    {
        Assert.Equal(D("2027-12-31"), UpkeepDates.Next(new Rhythm.Yearly(12, 31), D("2027-01-02"), D("2026-12-31"), Early));
        Assert.Equal(D("2028-01-01"), UpkeepDates.Next(new Rhythm.Yearly(1, 1), D("2026-12-30"), D("2027-01-01"), Early));
    }

    [Theory]
    [InlineData("2026-12-27", "2027-03-27")]
    [InlineData("2026-11-30", "2027-02-28")]
    public void One_never_done_starts_from_today(string today, string next) => Assert.Equal(D(next), UpkeepDates.First(new Rhythm.Months(3), null, D(today), Early));

    [Fact]
    public void One_last_done_long_ago_is_overdue_not_forgiven() => Assert.Equal(D("2026-04-01"), UpkeepDates.First(new Rhythm.Months(3), D("2026-01-01"), D("2026-12-27"), Early));

    [Theory]
    [InlineData(null, "2026-10-01", "2026-10-01")] // today is the day
    [InlineData(null, "2026-10-02", "2027-10-01")]
    [InlineData("2026-09-20", "2026-09-25", "2027-10-01")] // done days ago: not again next week
    [InlineData("2024-10-01", "2026-12-27", "2027-10-01")]
    public void A_day_of_the_year_newly_set(string? last, string today, string next) => Assert.Equal(D(next), UpkeepDates.First(new Rhythm.Yearly(10, 1), last is null ? null : D(last), D(today), Early));

    [Fact]
    public void Always_moves_on()
    {
        Rhythm[] all = [new Rhythm.Weeks(1), new Rhythm.Months(1), new Rhythm.Yearly(2, 29), new Rhythm.Yearly(7, 15)];
        foreach (var rhythm in all)
        {
            for (var done = D("2027-01-01"); done < D("2029-01-01"); done = done.AddDays(1))
            {
                Assert.True(UpkeepDates.Next(rhythm, done, D("2027-02-28"), Early) > done, $"{rhythm} done {done:O}");
                Assert.True(UpkeepDates.First(rhythm, done, done, Early) > done, $"{rhythm} set {done:O}");
            }
        }
    }

    private static DateOnly On(int month, int day) => new(2026, month, day);

    [Fact]
    public void Writing_down_an_older_time_moves_nothing()
    {
        var christmas = new Rhythm.Yearly(12, 25);
        var once = UpkeepDates.Finish(christmas, new(On(12, 25), null), On(12, 26), Early);
        Assert.Equal(new JobDates(new(2027, 12, 25), On(12, 26)), once);
        Assert.Equal(once, UpkeepDates.Finish(christmas, once, On(3, 1), Early));
        // The same day written down twice is still this year's.
        Assert.Equal(once, UpkeepDates.Finish(christmas, once, On(12, 26), Early));
    }

    [Fact]
    public void Without_one_of_its_records_a_job_is_as_if_it_had_never_been()
    {
        var rhythm = new Rhythm.Months(1);
        List<Finished> all = [];
        var dates = new JobDates(On(1, 1), null);
        foreach (var on in (DateOnly[])[On(1, 5), On(2, 10), On(1, 20), On(3, 15)])
        {
            var after = UpkeepDates.Finish(rhythm, dates, on, Early);
            all.Add(new(Guid.CreateVersion7(), on, dates, after.Due));
            dates = after;
        }

        // Whichever goes, and whatever order they all go in.
        for (var first = 0; first < 4; first++)
        {
            for (var second = 0; second < 3; second++)
            {
                var (rest, now) = UpkeepDates.Without(rhythm, all, all[first].Id, dates, Early);
                Assert.Equal((rest.Max(r => r.DoneOn), rest.Max(r => r.DoneOn).AddMonths(1)), (now.Done, now.Due));
                (rest, now) = UpkeepDates.Without(rhythm, rest, rest[second].Id, now, Early);
                Assert.Equal((rest.Max(r => r.DoneOn), rest.Max(r => r.DoneOn).AddMonths(1)), (now.Done, now.Due));
                while (rest.Count > 0) (rest, now) = UpkeepDates.Without(rhythm, rest, rest[0].Id, now, Early);
                Assert.Equal(new JobDates(On(1, 1), null), now);
            }
        }
    }

    [Fact]
    public void A_date_somebody_chose_between_two_times_stays()
    {
        var rhythm = new Rhythm.Months(1);
        // Done on 5 January, put off from 5 February to 1 June, and done then.
        Finished first = new(Guid.CreateVersion7(), On(1, 5), new(On(1, 1), null), On(2, 5)), second = new(Guid.CreateVersion7(), On(6, 1), new(On(6, 1), On(1, 5), DueBy.Person), On(7, 1));
        var (rest, now) = UpkeepDates.Without(rhythm, [first, second], first.Id, new(On(7, 1), On(6, 1)), Early);
        Assert.Equal(new JobDates(On(7, 1), On(6, 1)), now);
        Assert.Equal(new JobDates(On(6, 1), null, DueBy.Person), UpkeepDates.Without(rhythm, rest, second.Id, now, Early).Dates);
    }

    [Fact]
    public void After_a_new_schedule_what_nobody_chose_is_worked_out_again()
    {
        var yearly = new Rhythm.Months(12);
        var now = new JobDates(new(2027, 3, 10), On(3, 10), DueBy.Schedule);
        Finished mistake = new(Guid.CreateVersion7(), On(3, 10), new(On(3, 7), null, DueBy.Person), On(4, 10));
        // It was somebody's date before, and is again.
        Assert.Equal(new JobDates(On(3, 7), null, DueBy.Person), UpkeepDates.Without(yearly, [mistake], mistake.Id, now, Early).Dates);
        // It was the old schedule's: now it's the new one's, from when it was done before that, or never: then there's nothing to count from, and it stays.
        mistake = mistake with { Before = new(On(3, 7), On(2, 7)) };
        Assert.Equal(new JobDates(new(2027, 2, 7), On(2, 7), DueBy.Schedule), UpkeepDates.Without(yearly, [mistake], mistake.Id, now, Early).Dates);
        mistake = mistake with { Before = new(On(3, 7), null) };
        Assert.Equal(new JobDates(new(2027, 3, 10), null, DueBy.Schedule), UpkeepDates.Without(yearly, [mistake], mistake.Id, now, Early).Dates);
        // Chosen since, it stays.
        Assert.Equal(new JobDates(On(9, 1), null, DueBy.Person), UpkeepDates.Without(yearly, [mistake], mistake.Id, new(On(9, 1), On(3, 10), DueBy.Person), Early).Dates);
    }

    /// <summary>Monthly, done on 10 January, and made every 1 October two days later.</summary>
    [Fact]
    public void An_old_record_taken_back_neither_skips_a_year_nor_puts_off_what_is_overdue()
    {
        var yearly = new Rhythm.Yearly(10, 1);
        Finished january = new(Guid.CreateVersion7(), On(1, 10), new(On(1, 8), null), On(2, 10)), october = new(Guid.CreateVersion7(), On(10, 2), new(On(10, 1), On(1, 10), DueBy.Schedule), D("2027-10-01"));
        Assert.Equal(new JobDates(D("2027-10-01"), On(10, 2)), UpkeepDates.Without(yearly, [january, october], january.Id, new(D("2027-10-01"), On(10, 2)), Early).Dates);
        Assert.Equal(new JobDates(On(10, 1), null, DueBy.Schedule), UpkeepDates.Without(yearly, [january], january.Id, new(On(10, 1), On(1, 10), DueBy.Schedule), Early).Dates);
        Assert.Equal(new JobDates(On(7, 10), null, DueBy.Schedule), UpkeepDates.Without(new Rhythm.Months(6), [january], january.Id, new(On(7, 10), On(1, 10), DueBy.Schedule), Early).Dates);

        // Said to be done on 20 September by mistake, this year's was passed over. It's due after all, unless it was done just before that too.
        Finished mistake = new(Guid.CreateVersion7(), On(9, 20), new(On(9, 18), On(8, 1)), On(10, 20));
        var skipped = new JobDates(D("2027-10-01"), On(9, 20), DueBy.Schedule);
        Assert.Equal(new JobDates(On(10, 1), On(8, 1), DueBy.Schedule), UpkeepDates.Without(yearly, [mistake], mistake.Id, skipped, Early).Dates);
        mistake = mistake with { Before = new(On(9, 18), On(8, 18)) };
        Assert.Equal(new JobDates(D("2027-10-01"), On(8, 18), DueBy.Schedule), UpkeepDates.Without(yearly, [mistake], mistake.Id, skipped, Early).Dates);
    }

    [Fact]
    public void A_record_that_changed_no_dates_changes_none_when_it_goes()
    {
        // Done on 1 March, put off to 1 May, an older time written down, and then made every six months.
        Finished march = new(Guid.CreateVersion7(), On(3, 1), new(On(3, 1), null), On(4, 1)), older = new(Guid.CreateVersion7(), On(2, 1), new(On(5, 1), On(3, 1), DueBy.Person), On(5, 1));
        var now = new JobDates(On(9, 1), On(3, 1), DueBy.Schedule);
        Assert.Equal(now, UpkeepDates.Without(new Rhythm.Months(6), [march, older], older.Id, now, Early).Dates);
    }

    /// <summary>Taken back one after another, in either order, no old schedule's date comes back.</summary>
    [Fact]
    public void Two_taken_back_after_a_new_schedule_leave_the_new_ones_date()
    {
        // Every 3 April, never done, then marked done twice. Then every two weeks.
        var (weeks, start, second) = (new Rhythm.Weeks(2), new JobDates(D("2027-04-03"), null, DueBy.Schedule), new JobDates(D("2028-04-03"), D("2027-01-14")));
        Finished a = new(Guid.CreateVersion7(), D("2027-01-14"), start, D("2028-04-03")), b = new(Guid.CreateVersion7(), D("2027-01-15"), second, D("2028-04-03"));
        var now = new JobDates(D("2027-01-29"), D("2027-01-15"), DueBy.Schedule);
        foreach (var (first, last) in new[] { (a, b), (b, a) })
        {
            var (rest, dates) = UpkeepDates.Without(weeks, [a, b], first.Id, now, Early);
            dates = UpkeepDates.Without(weeks, rest, last.Id, dates, Early).Dates;
            Assert.Null(dates.Done);
            Assert.InRange(dates.Due!.Value, D("2027-01-28"), D("2027-02-04"));
        }
    }

    /// <summary>"I did it today, so every year from today", and then it hadn't been.</summary>
    [Fact]
    public void Made_yearly_on_the_day_it_was_said_to_be_done_it_is_due_that_day_when_taken_back()
    {
        Finished mistake = new(Guid.CreateVersion7(), On(3, 28), new(On(6, 14), null, DueBy.Schedule), D("2027-06-14"));
        var (_, dates) = UpkeepDates.Without(new Rhythm.Yearly(3, 28), [mistake], mistake.Id, new(D("2027-03-28"), On(3, 28), DueBy.Schedule), Early);
        Assert.Equal(new JobDates(On(3, 28), null, DueBy.Schedule), dates);
    }
}
