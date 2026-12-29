using Potager.Rules;

namespace Potager.UnitTests;

public class WithholdingTests
{
    // A Sunday.
    private static readonly DateOnly Day = new(2027, 1, 3), Planted = new(2026, 10, 1);

    private static Sprayed Spray(int? days, DateOnly? on = null, int hour = 7, DateOnly? planted = null, string product = "Copper") =>
        new(Guid.NewGuid(), Guid.NewGuid(), product, new DateTimeOffset((on ?? Day).ToDateTime(new(hour, 0)), TimeSpan.Zero), on ?? Day, days, planted ?? Planted);

    [Theory]
    [InlineData(1, "2027-01-05")]
    [InlineData(3, "2027-01-07")]
    [InlineData(14, "2027-01-18")]
    public void The_day_of_spraying_isnt_one_of_the_labels_days(int days, string first)
    {
        var until = DateOnly.Parse(first, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(until, Withholding.On(Day, [Spray(days)])?.Until);
        Assert.NotNull(Withholding.On(until.AddDays(-1), [Spray(days)]));
        Assert.Null(Withholding.On(until, [Spray(days)]));
    }

    [Fact]
    public void A_label_that_says_none_has_no_wait() => Assert.Null(Withholding.On(Day, [Spray(0)]));

    [Fact]
    public void No_days_recorded_gives_no_date_and_says_check_for_as_long_as_it_takes()
    {
        var held = Withholding.On(Day.AddDays(200), [Spray(null)]);
        Assert.Null(held!.Until);
        Assert.Equal("Sprayed yesterday with Copper: check the label before picking.", Withholding.On(Day.AddDays(1), [Spray(null)])!.Says(Day.AddDays(1)));
    }

    [Fact]
    public void What_went_in_after_isnt_covered_and_what_went_in_that_day_is()
    {
        Assert.Null(Withholding.On(Day.AddDays(1), [Spray(7, planted: Day.AddDays(1))]));
        Assert.Null(Withholding.On(Day.AddDays(1), [Spray(null, planted: Day.AddDays(1))]));
        Assert.NotNull(Withholding.On(Day.AddDays(1), [Spray(7, planted: Day)]));
    }

    [Fact]
    public void The_longest_wait_wins_whichever_was_last()
    {
        var held = Withholding.On(Day.AddDays(3), [Spray(14, product: "Long"), Spray(1, Day.AddDays(3), product: "Short")]);
        Assert.Equal((Day.AddDays(15), "Long"), (held!.Until, held.By!.Product));
    }

    [Fact]
    public void One_with_days_doesnt_hide_one_without()
    {
        var says = Withholding.On(Day, [Spray(1, product: "Soap"), Spray(null, product: "Copper")])!.Says(Day);
        Assert.Equal("No picking until Tuesday 5 January. Sprayed today with Copper: check the label before picking.", says);
    }

    [Fact]
    public void Picked_before_it_was_sprayed_that_day_isnt_too_early()
    {
        var spray = Spray(3, hour: 17);
        Assert.Null(Withholding.On(Day, [spray], spray.At.AddHours(-9)));
        Assert.NotNull(Withholding.On(Day, [spray], spray.At.AddMinutes(5)));
        // Before the day it was sprayed, nothing is held.
        Assert.Null(Withholding.On(Day.AddDays(-1), [spray], spray.At.AddDays(2)));
    }

    [Fact]
    public void A_harvest_says_what_was_sprayed_and_what_the_label_asks() =>
        Assert.Equal("Picked too early: sprayed yesterday with Copper, 1 day on the label.", Withholding.On(Day.AddDays(1), [Spray(1)])!.Picked(Day.AddDays(1)));

    [Fact]
    public void Nothing_it_says_calls_picking_safe()
    {
        foreach (var held in new[] { Withholding.On(Day, [Spray(3)])!, Withholding.On(Day, [Spray(null)])! })
            Assert.DoesNotContain("safe", held.Says(Day) + held.Picked(Day), StringComparison.OrdinalIgnoreCase);
    }
}
