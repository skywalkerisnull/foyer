using Potager.Rules;

namespace Potager.UnitTests;

public class SeasonTests
{
    private static DateOnly D(string day) => DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(8, 1, new[] { 8, 9, 10, 11, 12, 1 })]
    [InlineData(3, 5, new[] { 3, 4, 5 })]
    [InlineData(12, 12, new[] { 12 })]
    [InlineData(12, 1, new[] { 12, 1 })]
    [InlineData(1, 12, new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 })]
    [InlineData(7, 6, new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 })]
    public void A_window_has_its_months_and_no_others(int from, int to, int[] months) => Assert.Equal(months.Order(), Enumerable.Range(1, 12).Where(new SowingWindow(from, to).Has));

    [Theory]
    // Over the new year, from either side of it.
    [InlineData(8, 1, "2026-08-01", "2026-08-01", "2027-01-31")]
    [InlineData(8, 1, "2026-12-31", "2026-08-01", "2027-01-31")]
    [InlineData(8, 1, "2027-01-01", "2026-08-01", "2027-01-31")]
    [InlineData(8, 1, "2027-01-31", "2026-08-01", "2027-01-31")]
    [InlineData(12, 1, "2027-01-15", "2026-12-01", "2027-01-31")]
    [InlineData(3, 5, "2027-04-10", "2027-03-01", "2027-05-31")]
    [InlineData(4, 4, "2027-04-10", "2027-04-01", "2027-04-30")]
    // A leap year's February.
    [InlineData(8, 2, "2027-10-10", "2027-08-01", "2028-02-29")]
    [InlineData(8, 2, "2028-02-29", "2027-08-01", "2028-02-29")]
    [InlineData(8, 2, "2027-02-10", "2026-08-01", "2027-02-28")]
    public void Around_a_day_it_opens_and_closes_once(int from, int to, string on, string first, string last) => Assert.Equal((D(first), D(last)), new SowingWindow(from, to).Around(D(on)));

    [Theory]
    [InlineData(8, 1, "2027-02-01")]
    [InlineData(8, 1, "2026-07-31")]
    [InlineData(3, 5, "2027-06-01")]
    [InlineData(1, 12, "2027-06-01")]
    [InlineData(5, 4, "2027-06-01")]
    public void Closed_or_always_open_has_no_run_of_days(int from, int to, string on) => Assert.Null(new SowingWindow(from, to).Around(D(on)));

    [Theory]
    [InlineData("2027-01-10", false)] // 22 days, counting both
    [InlineData("2027-01-11", true)]
    [InlineData("2027-01-31", true)]
    [InlineData("2027-02-01", false)]
    [InlineData("2026-12-31", false)]
    public void The_last_weeks_are_three(string on, bool last) => Assert.Equal(last, new SowingWindow(8, 1).IsLastWeeks(D(on)));

    [Fact]
    public void All_year_never_has_last_weeks() => Assert.False(new SowingWindow(1, 12).IsLastWeeks(D("2026-12-31")));

    [Theory]
    [InlineData(null, null), InlineData(3, null), InlineData(null, 3), InlineData(0, 4), InlineData(3, 13)]
    public void Half_a_window_is_none(int? from, int? to) => Assert.Null(SowingWindow.Of(from, to));

    [Theory]
    [InlineData("2026-12-01", "Summer 2026–27", "2026-12-01", "2027-02-28")]
    [InlineData("2028-02-29", "Summer 2027–28", "2027-12-01", "2028-02-29")]
    [InlineData("2027-01-01", "Summer 2026–27", "2026-12-01", "2027-02-28")]
    [InlineData("2027-03-01", "Autumn 2027", "2027-03-01", "2027-05-31")]
    [InlineData("2027-08-31", "Winter 2027", "2027-06-01", "2027-08-31")]
    [InlineData("2027-11-30", "Spring 2027", "2027-09-01", "2027-11-30")]
    [InlineData("2099-12-05", "Summer 2099–00", "2099-12-01", "2100-02-28")]
    public void Seasons_are_the_southern_ones(string on, string name, string from, string to) => Assert.Equal(new GardenSeason(name, D(from), D(to)), GardenSeason.Of(D(on)));

    [Fact]
    public void Ready_is_the_soonest_its_plant_takes()
    {
        Assert.Equal(D("2027-03-31"), PlantingRules.ExpectedReady(D("2026-12-31"), 90));
        Assert.Equal(D("2028-03-01"), PlantingRules.ExpectedReady(D("2028-02-28"), 2));
        Assert.Null(PlantingRules.ExpectedReady(D("2026-12-31"), null));
        Assert.Null(PlantingRules.ExpectedReady(D("2026-12-31"), 0));
    }

    [Theory]
    [InlineData("2027-01-01", null, true), InlineData("2027-01-02", null, false), InlineData(null, null, false), InlineData("2026-12-01", "2026-12-20", false)]
    public void Its_ready_from_its_day_until_its_finished(string? ready, string? finished, bool expected) =>
        Assert.Equal(expected, PlantingRules.IsReady(ready is null ? null : D(ready), finished is null ? null : D(finished), D("2027-01-01")));

    [Theory]
    [InlineData("2026-12-01", "2026-12-01", "2026-12-01", "")]
    [InlineData("2027-01-02", null, null, "started_on")]
    [InlineData("2026-12-10", "2026-12-09", null, "ready_on")]
    [InlineData("2026-12-10", null, "2026-12-09", "finished_on")]
    [InlineData("2026-12-10", null, "2027-01-02", "finished_on")]
    public void Dates_come_in_order_and_not_from_the_future(string started, string? ready, string? finished, string wrong) =>
        Assert.Equal(wrong, string.Join(",", PlantingRules.Check(D(started), ready is null ? null : D(ready), finished is null ? null : D(finished), D("2027-01-01")).Select(w => w.Field)));

    [Fact]
    public void The_time_on_the_wall_is_the_households()
    {
        var sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 21, 0, 0, TimeSpan.Zero), GardenClock.At(D("2026-12-27"), new(8, 0), sydney));
        // 2:30 am doesn't happen the night the clocks go forward.
        Assert.Equal(new DateTimeOffset(2026, 10, 3, 16, 30, 0, TimeSpan.Zero), GardenClock.At(D("2026-10-04"), new(2, 30), sydney));
    }

    [Fact]
    public void The_day_is_the_households_wherever_the_server_is()
    {
        var zones = new SetZones { Home = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland") };
        var clock = new GardenClock(new FixedClock(new(2026, 6, 1, 12, 30, 0, TimeSpan.Zero)), zones);
        Assert.Equal((D("2026-06-02"), D("2026-06-01")), (clock.Today, clock.DayOf(new(2026, 6, 1, 11, 59, 0, TimeSpan.Zero))));
        // It's asked for each time, so moving house needs no restart.
        zones.Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Perth");
        Assert.Equal(D("2026-06-01"), clock.Today);
    }

    private sealed class SetZones : IZones
    {
        public required TimeZoneInfo Home { get; set; }
        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => throw new InvalidOperationException("The garden goes by the household's.");
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => throw new InvalidOperationException("The garden goes by the household's.");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void Weights_add_up_and_numbers_stay_apart()
    {
        var (tomato, basil) = (Guid.NewGuid(), Guid.NewGuid());
        var totals = HarvestRules.Totals([new(tomato, "Tomatoes", 600, Measure.Gram), new(tomato, "Tomatoes", 1.25m, Measure.Kilogram), new(tomato, "Tomatoes", 4, Measure.Each), new(basil, "Basil", 1, Measure.Bunch), new(basil, "Basil", 999, Measure.Gram)]);
        Assert.Equal([new(basil, "Basil", 999, Measure.Gram), new(basil, "Basil", 1, Measure.Bunch), new(tomato, "Tomatoes", 1.85m, Measure.Kilogram), new(tomato, "Tomatoes", 4, Measure.Each)], totals);
        Assert.Equal(["999 g", "1 bunch", "1.85 kg", "4"], totals.Select(t => HarvestRules.Say(t.Amount, t.Unit)));
        Assert.Equal("1,200 g", HarvestRules.Say(1200.0m, Measure.Gram));
    }
}
