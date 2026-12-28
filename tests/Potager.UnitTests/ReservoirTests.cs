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
        Assert.Null(At(6, []));
        Assert.Null(At(6, Days(30, null)));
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
        Assert.Equal(1.2, Learn(1.2, 0.5, FoundLeft.Empty, days: 2));
        Assert.Equal(1.2, Learn(1.2, 0.9, FoundLeft.Empty));
        Assert.Equal(1.2, Learn(1.2, 0.5, FoundLeft.Empty, rain: true));
        Assert.Equal(1.2, Learn(1.2, null, FoundLeft.Empty));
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
