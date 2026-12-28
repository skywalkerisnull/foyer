using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>How long a wicking box lasts. The worked example is the plan's (its own notes, 10.2); the weather is invented.</summary>
public sealed class ReservoirTests
{
    private static readonly DateOnly Day0 = new(2026, 11, 30);
    private static readonly WickingBox Box = new(2.4 * 1.2, 300, 1.2);
    private static readonly Crop[] Grown = [new(new(2026, 8, 1), new(2026, 12, 1))];

    private static DateTime Start(int day) => Day0.AddDays(day).ToDateTime(TimeOnly.MinValue);
    private static WaterDay[] Days(int count, double? et0 = 5.5, params (int Day, double Rain)[] rain) => [.. Enumerable.Range(0, count).Select(d => new WaterDay(Day0.AddDays(d), et0, rain.Where(r => r.Day == d).Sum(r => r.Rain)))];
    // Day 1 of the plan's example is the first whole day, so the end of day n is the start of n + 1 here.
    private static Level? At(int day, IEnumerable<WaterDay> days, WickingBox? box = null, IReadOnlyCollection<Crop>? crops = null, Func<int, double?>? usual = null) => Reservoir.Estimate(box ?? Box, crops ?? Grown, days, usual ?? (_ => null), Start(0), Start(day));
    private static double Litres(Level? level) => Math.Round(level!.Left * 300, 1);

    [Fact]
    public void The_worked_example_is_low_on_day_thirteen()
    {
        var days = Days(30, 5.5, (3, 12));
        Assert.Equal([280.0, 260.1, 240.1, 254.7, 234.8], Enumerable.Range(1, 5).Select(d => Litres(At(d, days))));
        Assert.Equal((95.1, 75.1), (Litres(At(12, days)), Litres(At(13, days))));
        // Low at the end of the fourteenth, so filled by the thirteenth.
        var level = At(5, days)!;
        Assert.Equal((Day0.AddDays(12), false, false), (level.FillBy, level.Low, level.Empty));
        Assert.Equal(Day0.AddDays(16), level.EmptyOn);
    }

    [Fact]
    public void Without_the_rain_its_day_eleven() => Assert.Equal(Day0.AddDays(10), At(5, Days(30))!.FillBy);

    [Fact]
    public void Rain_under_two_millimetres_doesnt_count()
    {
        Assert.Equal(Litres(At(6, Days(30))), Litres(At(6, Days(30, 5.5, (2, 1.9), (3, 1.9)))));
        Assert.True(Litres(At(6, Days(30, 5.5, (2, 2)))) > Litres(At(6, Days(30))));
    }

    [Theory]
    [InlineData(7, -30, true), InlineData(1, -30, false), InlineData(1, 45, true), InlineData(7, 45, false), InlineData(7, -10, false), InlineData(1, 5, false)]
    public void Its_cool_when_it_is_there(int month, double latitude, bool cool) => Assert.Equal(cool, Reservoir.IsCool(month, latitude));

    [Fact]
    public void Rain_cant_fill_it_past_full()
    {
        var level = At(9, Days(30, 5.5, (7, 80)))!;
        Assert.Equal((280.0, Day0.AddDays(7), Day0.AddDays(7)), (Litres(level), level.RainFilled, level.Drenched));
        Assert.StartsWith("Yesterday's rain probably filled it. After that much rain", string.Join(' ', Reservoir.Says(At(8, Days(30, 5.5, (7, 80)))!, Day0.AddDays(8))));
        // There was next to nothing to fill.
        Assert.Null(At(3, Days(30, 5.5, (0, 80)))!.RainFilled);
    }

    [Fact]
    public void An_empty_box_uses_little_and_a_young_crop_less_than_a_grown_one()
    {
        DateOnly started = new(2026, 9, 1);
        Crop[] crop = [new(started, started.AddDays(100))];
        Assert.Equal([0.7, 0.7, 0.868, 1.05, 1.05], ((int[])[0, 25, 37, 50, 130]).Select(d => Math.Round(Reservoir.Kc(crop, started.AddDays(d)), 3)));
        Assert.Equal((0.3, 0.3, 1.05), (Reservoir.Kc([], started), Reservoir.Kc([new(started, null, started.AddDays(5))], started.AddDays(5)), Reservoir.Kc([new(started, null)], started)));
        // The thirstiest counts.
        Assert.Equal(1.05, Reservoir.Kc([.. crop, new(started.AddDays(-90), started.AddDays(10))], started));
    }

    [Fact]
    public void Past_the_forecast_it_goes_by_the_last_weeks_mean()
    {
        // Eight days known, wet ones among them, and then nothing: the rain isn't assumed to go on.
        Assert.Equal(Day0.AddDays(10), At(7, Days(8))!.FillBy);
        // A gap in the past takes the month's usual, or the days around it when that isn't known.
        WaterDay[] gap = [.. Days(30).Where(d => d.Day != Day0.AddDays(2))];
        Assert.Equal(Litres(At(6, Days(30))), Litres(At(6, gap)));
        Assert.True(Litres(At(6, gap, usual: _ => 1)) > Litres(At(6, gap)));
        // Nothing but the usual.
        Assert.Equal(Litres(At(6, Days(30))), Litres(At(6, [], usual: _ => 5.5)));
        // Nothing at all: hot, dry days, and it says so.
        var early = At(6, [])!;
        Assert.Equal((true, Litres(At(6, Days(30, Reservoir.HotDayEt0)))), (early.NoWeather, Litres(early)));
        Assert.Equal(["An estimate, and an early one: there's no weather to go by, so every day counts as hot and dry."], Reservoir.Says(early, Day0.AddDays(6)));
        Assert.True(At(6, Days(30, null))!.NoWeather);
        Assert.False(At(6, Days(30))!.NoWeather);
    }

    [Fact]
    public void Part_of_a_day_uses_part_of_it()
    {
        var level = Reservoir.Estimate(Box, Grown, Days(30), _ => null, Start(0).AddHours(12), Start(1).AddHours(6));
        Assert.Equal(Math.Round(300 - 19.9584 * 0.75, 1), Litres(level));
        // Just filled.
        Assert.Equal(300, Litres(Reservoir.Estimate(Box, Grown, Days(30), _ => null, Start(3).AddHours(9), Start(3).AddHours(9))));
    }

    [Fact]
    public void Low_is_now_and_empty_stays_empty()
    {
        var low = At(12, Days(30))!;
        Assert.Equal((true, false, Day0.AddDays(12)), (low.Low, low.Empty, low.FillBy));
        var empty = At(20, Days(30))!;
        Assert.Equal((0.0, true, Day0.AddDays(20)), (empty.Left, empty.Empty, empty.FillBy));
    }

    [Fact]
    public void A_hot_day_coming_brings_the_fill_forward_in_words()
    {
        WaterDay[] days = [.. Days(30).Select(d => d.Day == Day0.AddDays(10) ? d with { MaxC = 38 } : d with { MaxC = 30 })];
        var level = At(8, days)!;
        // By the usual sum it's the 10th day; the 10th is the hot one.
        Assert.Equal((Day0.AddDays(9), Day0.AddDays(10)), (level.FillBy, level.Hot));
        Assert.StartsWith("Hot days coming: fill it before Thursday.", Reservoir.Says(level, Day0.AddDays(8)).First());
        // Full enough to see it out.
        Assert.Null(At(4, [.. Days(30).Select(d => d.Day == Day0.AddDays(5) ? d with { MaxC = 40 } : d)])!.Hot);
    }

    private static double Learn(double factor, double? left, FoundLeft found, int days = 9, bool rain = false) => Math.Round(Reservoir.Learn(factor, left, found, TimeSpan.FromDays(days), rain), 2);

    [Fact]
    public void Found_empty_early_raises_the_factor_by_the_root() => Assert.Equal(1.70, Learn(1.2, 0.52, FoundLeft.Empty));

    [Fact]
    public void Found_empty_only_ever_raises_it() => Assert.Equal(1.2, Learn(1.2, 0, FoundLeft.Empty));

    [Fact]
    public void Found_as_expected_changes_almost_nothing()
    {
        Assert.Equal(1.22, Learn(1.2, 0.52, FoundLeft.AboutHalf));
        Assert.True(Learn(1.2, 0.3, FoundLeft.NearlyFull) < 1.2);
    }

    [Fact]
    public void Too_soon_or_too_little_used_teaches_nothing()
    {
        Assert.Equal(1.2, Learn(1.2, 0.75, FoundLeft.AboutHalf, days: 2));
        Assert.Equal(1.2, Reservoir.Learn(1.2, 0.5, FoundLeft.Empty, TimeSpan.FromHours(20), false));
        Assert.Equal(1.2, Learn(1.2, 0.9, FoundLeft.AboutHalf));
        Assert.Equal(1.2, Learn(1.2, 0.5, FoundLeft.Empty, rain: true));
        Assert.Equal(1.2, Learn(1.2, null, FoundLeft.Empty));
    }

    // Nobody's figures: a hot week, 7 mm a day, and something grown in it.
    private static readonly DateTime Eight = Start(0).AddHours(8);
    private static Level Small(int litres, double hours = 0, double et0 = 7, double area = 0.47 * 0.47) => Reservoir.Estimate(new(area, litres, 1.2), Grown, Days(30, et0), _ => null, Eight, Eight.AddHours(hours))!;

    [Theory]
    [InlineData(10, 2, 3), InlineData(18, 4, 6), InlineData(25, 6, 9)]
    public void A_small_box_in_a_hot_week_is_said_in_time(int litres, int fillBy, int empty)
    {
        var level = Small(litres);
        Assert.Equal((Day0.AddDays(fillBy), Day0.AddDays(empty)), (level.FillBy, level.EmptyOn));
        // Seven that morning, when it's said, it still has some in it.
        Assert.True(Small(litres, (fillBy * 24) - 1).Left > 0.15);
    }

    [Fact]
    public void It_isnt_asked_for_again_the_day_its_filled()
    {
        // Five litres, and as dry as it gets: low by the next day.
        var level = Small(5, et0: 10);
        Assert.Equal(Day0.AddDays(1), level.FillBy);
        // The hot day after doesn't bring it back to today either.
        Assert.Equal(Day0.AddDays(1), Reservoir.Estimate(new(0.22, 5, 1.2), Grown, Days(30, 10).Select(d => d with { MaxC = 41 }), _ => null, Eight, Eight)!.FillBy);
        // Only looked at, and low tomorrow: today.
        Assert.Equal(Day0, Reservoir.Estimate(new(0.22, 10, 1.2), Grown, Days(30), _ => null, Eight, Eight, 0.5)!.FillBy);
    }

    [Fact]
    public void A_small_one_uses_more_for_its_size_and_a_big_one_doesnt()
    {
        Assert.Equal([1.4, 1.4, 1.2, 1, 1], ((double[])[0.2, 0.5, 0.75, 1, 2.88]).Select(a => Math.Round(Reservoir.Edge(a), 2)));
        // What it has been found to use counts as much in a small one: 1.4 of 2.4, and not the 2.5 that is the most to learn.
        Assert.Equal(1 - (7 * 1.05 * 2.4 * 1.4 * 0.2209 / 100), Reservoir.Estimate(new(0.2209, 100, 2.4), Grown, Days(30, 7), _ => null, Eight, Eight.AddHours(24)).Left, 6);
    }

    [Theory]
    [InlineData(1, 0.95, 1.7), InlineData(2, 0.75, 1.7), InlineData(9, 1, 1.7)]
    public void Empty_always_teaches_after_a_day(int days, double left, double factor) => Assert.Equal(factor, Learn(1.2, left, FoundLeft.Empty, days));

    [Fact]
    public void One_nobody_has_said_anything_of_is_counted_as_planted()
    {
        // Bare soil would last till the third week. Grown tomatoes that weren't entered don't.
        var (unsaid, grown) = (At(1, Days(30), Box with { Unsaid = true }, [])!, At(1, Days(30))!);
        Assert.Equal((grown.FillBy, grown.Left, true, false), (unsaid.FillBy, unsaid.Left, unsaid.Assumed, grown.Assumed));
        Assert.Contains("Counted as planted: say what's in it.", Reservoir.Says(unsaid, Day0.AddDays(1)));
        // Once something has been, and has come out, it's bare.
        Assert.True(At(1, Days(30), crops: [])!.FillBy > grown.FillBy!.Value.AddDays(14));
    }

    [Fact]
    public void Rain_that_hasnt_surely_fallen_doesnt_put_it_off()
    {
        var dry = At(5, Days(30))!;
        var forecast = At(5, Days(30, 5.5, (5, 60), (6, 60)))!;
        Assert.Equal((dry.Left, dry.FillBy, dry.EmptyOn, null, null, true), (forecast.Left, forecast.FillBy, forecast.EmptyOn, forecast.RainFilled, forecast.Drenched, forecast.RainToday));
        Assert.Contains("Today's rain isn't counted until tomorrow.", Reservoir.Says(forecast, Day0.AddDays(5)));
        Assert.True(At(6, Days(30, 5.5, (5, 60)))!.Left > dry.Left);
    }

    [Fact]
    public void Well_above_low_is_forgotten_and_a_wavering_forecast_isnt_enough()
    {
        static Level Now(double left, int? by) => new(left, by is { } days ? Day0.AddDays(days) : null, null, null, null, null, false, false);
        Assert.True(Reservoir.IsWell(Now(0.75, 2), 0, Day0));
        Assert.False(Reservoir.IsWell(Now(0.75, 1), 0, Day0));
        Assert.True(Reservoir.IsWell(Now(1, null), 3, Day0));
        Assert.False(Reservoir.IsWell(Now(0.75, 0), 0, Day0));
        Assert.False(Reservoir.IsWell(Now(0.35, 2), 0, Day0));
        // Told three days ahead, and four days off is one waver from it.
        Assert.False(Reservoir.IsWell(Now(0.75, 4), 3, Day0));
        Assert.True(Reservoir.IsWell(Now(0.75, 5), 3, Day0));
    }

    [Fact]
    public void Two_days_teach_when_much_was_used() => Assert.Equal(1.7, Learn(1.2, 0.5, FoundLeft.Empty, days: 2));

    [Fact]
    public void What_a_float_shows_is_where_the_estimate_starts_again()
    {
        double Left(double from) => Reservoir.Estimate(Box, Grown, Days(30), _ => null, Start(4), Start(6), from)!.Left;
        Assert.Equal(Left(1) - 0.5, Left(0.5), 9);
        Assert.Equal((true, Day0.AddDays(4)), (Reservoir.Estimate(Box, Grown, Days(30), _ => null, Start(4), Start(4), 0.25)!.Low, Reservoir.Estimate(Box, Grown, Days(30), _ => null, Start(4), Start(4), 0.25)!.FillBy));
    }

    [Fact]
    public void Its_learned_from_the_last_time_it_was_full_and_not_the_last_look()
    {
        static Reading Fill(int day) => new(Start(day), 1, true);
        static Reading Look(int day, double left) => new(Start(day), left, false);
        Assert.Equal(0, Reservoir.Began([Fill(0)]));
        Assert.Equal(0, Reservoir.Began([Fill(0), Look(3, 0.75), Look(5, 0.5), Look(6, 0.5)]));
        Assert.Equal(2, Reservoir.Began([Fill(0), Look(3, 0.25), Look(5, 1), Look(6, 0.75)]));
        // Somebody filled it and never said.
        Assert.Equal(2, Reservoir.Began([Fill(0), Look(3, 0.25), Look(5, 0.75), Look(6, 0.5)]));
        Assert.Equal(0, Reservoir.Began([Look(3, 0.5)]));
    }

    [Theory]
    [InlineData(FoundLeft.Quarter, 1.5), InlineData(FoundLeft.AboutHalf, 1.22), InlineData(FoundLeft.ThreeQuarters, 0.87), InlineData(FoundLeft.Full, 1.2)]
    public void Each_quarter_teaches_its_own(FoundLeft found, double factor) => Assert.Equal(factor, Learn(1.2, 0.52, found));

    [Fact]
    public void From_half_its_what_was_used_since_that_counts()
    {
        Assert.Equal(1.34, Math.Round(Reservoir.Learn(1.2, 0.3, FoundLeft.Quarter, TimeSpan.FromDays(9), false, 0.5), 2));
        Assert.Equal(1.2, Reservoir.Learn(1.2, 0.3, FoundLeft.AboutHalf, TimeSpan.FromDays(9), false, 0.5));
    }

    [Fact]
    public void Didnt_look_teaches_nothing() => Assert.Equal(1.2, Learn(1.2, 0.5, FoundLeft.NotSaid));

    [Fact]
    public void The_factor_stays_between_a_half_and_two_and_a_half()
    {
        Assert.Equal(2.5, Learn(2.4, 0.5, FoundLeft.Empty));
        Assert.Equal(0.5, Learn(0.55, 0.1, FoundLeft.NearlyFull));
    }

    [Fact]
    public void What_isnt_known_is_said()
    {
        var level = At(5, Days(30).Select(d => d with { RainMm = null, Rough = true }))!;
        Assert.Equal(["Rain isn't counted: your weather doesn't have any in it.", "A rougher estimate, from the temperature alone: it learns each time you fill it."], Reservoir.Says(level, Day0.AddDays(5)));
        Assert.Equal(["about full", "about half left", "about a third left", "about a quarter left", "nearly empty", "probably empty"], ((double[])[1, 0.5, 0.33, 0.25, 0.05, 0]).Select(Reservoir.About));
    }
}
