using Potager.Rules;

namespace Potager.UnitTests;

public class DeltaTTests
{
    /// <summary>20° and 50% is the check published with it: a wet bulb of 13.69934.</summary>
    [Theory]
    [InlineData(20, 50, 6.301)]
    [InlineData(24, 45, 7.629)]
    [InlineData(31, 25, 13.08)]
    [InlineData(14, 92, 0.92)]
    public void Stulls_wet_bulb_matches_its_published_check(double celsius, double humidity, double delta) => Assert.Equal(delta, SprayRules.DeltaT(celsius, humidity), 0.006);

    [Fact]
    public void Fog_is_as_damp_as_the_sum_goes() => Assert.InRange(SprayRules.DeltaT(12, 100), 0, 0.5);
}

public class SprayRulesTests
{
    private static readonly TimeZoneInfo Home = TimeZoneInfo.CreateCustomTimeZone("ten", TimeSpan.FromHours(10), "ten", "ten");
    private static readonly SprayLimits Limits = new(15, 20, 24);
    private static readonly WeatherHour Fine = new(default, 22, 55, null, 0, 5, 10, 14, null, null, null, null, true, true);

    /// <summary>A minute or two after ten in the morning. The sun is up from 5 to 19.</summary>
    private static readonly DateTimeOffset Now = At(10).AddMinutes(2);

    private static DateTimeOffset At(int hour, int day = 3) => new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.FromHours(10)).AddHours(hour).ToUniversalTime();

    /// <param name="at">What's otherwise in an hour, counted from midnight today at home.</param>
    private static IReadOnlyList<SprayTime> Assess(Func<int, WeatherHour, WeatherHour?>? at = null, SprayLimits? limits = null, double? max = 28, bool sun = true, int hours = 24 * 6)
    {
        var all = Enumerable.Range(0, hours).Select(h => (at ?? ((_, w) => w))(h, Fine with { At = At(h) })).OfType<WeatherHour>().ToList();
        var days = Enumerable.Range(3, 6).Select(d => new WeatherDay(new(2026, 1, d), 14, max, 0, 5, 14, true, sun ? At(5, d) : null, sun ? At(19, d) : null, false)).ToList();
        return SprayRules.Assess(new("Mallee Hollow", Climate.WarmTemperate, -30.1, 150, Now, all, days, [], null, null, "", "", ""), Now, Home, limits ?? Limits);
    }

    [Fact]
    [Setting("home.clock")]
    public void Times_are_said_by_the_clock_of_whoever_is_asking()
    {
        var day = new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.FromHours(10));
        string[] Said() => [SprayRules.Clock(day.AddHours(9)), SprayRules.Clock(day.AddHours(12)), SprayRules.Clock(day.AddHours(15.5))];
        Assert.Equal(["9 am", "noon", "3:30 pm"], Said());
        using var words = Wording.For(new Foyer.Tests.Chosen().With(HouseSettings.Clock, "24"), default);
        Assert.Equal(["09:00", "12:00", "15:30"], Said());
    }

    private static SprayRule[] Fails(Func<WeatherHour, WeatherHour> change, SprayLimits? limits = null) => [.. Assess((_, w) => change(w), limits)[0].Fails];
    private static string[] Missing(Func<WeatherHour, WeatherHour> change, SprayLimits? limits = null, double? max = 28, bool sun = true) => [.. Assess((_, w) => change(w), limits, max, sun)[0].Missing];

    [Fact]
    public void A_fine_day_is_suitable_from_two_hours_after_sunrise_to_two_before_sunset() =>
        Assert.Equal([new(At(10), At(17)), new(At(7, 4), At(17, 4)), new(At(7, 5), At(17, 5)), new(At(7, 6), At(10, 6))], SprayRules.In(Assess()));

    [Fact]
    public void Night_is_never_offered() => Assert.All(Assess().Where(t => TimeZoneInfo.ConvertTime(t.At, Home).Hour is < 7 or >= 17), t => Assert.Equal([SprayRule.Light], t.Fails));

    [Theory]
    [InlineData(3.9, true)]
    [InlineData(4.1, false)]
    public void Too_still_is_judged_near_the_ground(double forecast, bool still) => Assert.Equal(still ? [SprayRule.Still] : [], Fails(w => w with { WindKmh = forecast }));

    [Theory]
    [InlineData(15, false)]
    [InlineData(15.1, true)]
    public void Too_windy_is_judged_as_forecast(double forecast, bool windy) => Assert.Equal(windy ? [SprayRule.Windy] : [], Fails(w => w with { WindKmh = forecast }));

    [Fact]
    public void Wind_at_two_metres_is_three_quarters_of_the_forecasts() => Assert.Equal(7.48, SprayRules.AtTwoMetres(10), 0.01);

    [Fact]
    public void Either_end_of_the_hour_can_refuse_it_and_neither_may_be_missing()
    {
        SprayTime Then(Func<WeatherHour, WeatherHour> change) => Assess((h, w) => h == 11 ? change(w) : w)[0];
        Assert.Equal([SprayRule.Windy], Then(w => w with { WindKmh = 16 }).Fails);
        Assert.Equal([SprayRule.Still], Then(w => w with { WindKmh = 2 }).Fails);
        Assert.Equal([SprayRule.Hot], Then(w => w with { TemperatureC = 31, HumidityPct = 60 }).Fails);
        Assert.Equal([SprayRule.Dry], Then(w => w with { HumidityPct = 20 }).Fails);
        Assert.Equal([SprayRule.Damp], Then(w => w with { HumidityPct = 95 }).Fails);
        Assert.Equal((null, "wind"), (Then(w => w with { WindKmh = null }).Suits, Then(w => w with { WindKmh = null }).Missing.Single()));
        Assert.Equal("temperature", Then(w => w with { TemperatureC = null }).Missing.Single());
        Assert.Equal("humidity", Then(w => w with { HumidityPct = null }).Missing.Single());
    }

    /// <summary>A sensor's wind stands in for the forecast's on the weather page, but how high it is nobody has said.</summary>
    [Theory]
    [InlineData(8, 22, SprayRule.Windy)]
    [InlineData(22, 8, SprayRule.Windy)]
    [InlineData(2, 10, SprayRule.Still)]
    [InlineData(10, 2, SprayRule.Still)]
    public void Whichever_is_stricter_of_the_sensor_and_the_forecast_is_gone_by(double sensor, double forecast, SprayRule rule) =>
        Assert.Equal([rule], Assess((h, w) => h == 10 ? w with { WindKmh = sensor, ForecastWindKmh = forecast } : w)[0].Fails);

    [Fact]
    public void Gusts_are_those_of_the_hour_ahead()
    {
        // Kept with the hour's end, so the one at 10 is of 9 to 10.
        Assert.Empty(Assess((h, w) => h == 10 ? w with { GustKmh = 40 } : w)[0].Fails);
        Assert.Equal([SprayRule.Gusty], Assess((h, w) => h == 11 ? w with { GustKmh = 21 } : w)[0].Fails);
    }

    [Fact]
    public void Too_dry_and_too_damp_both_refuse()
    {
        Assert.Equal([SprayRule.Dry], Fails(w => w with { TemperatureC = 30, HumidityPct = 25 }));
        Assert.Equal([SprayRule.Damp], Fails(w => w with { TemperatureC = 14, HumidityPct = 92 }));
    }

    [Fact]
    public void Over_thirty_is_too_hot() => Assert.Equal((0, SprayRule.Hot), (Fails(w => w with { TemperatureC = 30 }).Length, Fails(w => w with { TemperatureC = 30.1 }).Single()));

    [Fact]
    public void A_labels_not_above_rules_out_the_whole_hot_day()
    {
        Assert.Contains(SprayRule.HotDay, Assess(limits: Limits with { LabelMaxC = 25 })[0].Fails);
        Assert.Empty(Assess(limits: Limits with { LabelMaxC = 28 })[0].Fails);
        // The hours can be hotter than the day was said to be.
        Assert.Equal([SprayRule.HotDay], Assess((h, w) => h == 15 ? w with { TemperatureC = 29 } : w, Limits with { LabelMaxC = 28 })[0].Fails);
        Assert.Equal([SprayRule.HotDay], Assess((h, w) => h == 15 ? w with { TemperatureC = 29 } : w, Limits with { LabelMaxC = 28 }, max: null)[0].Fails);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    [InlineData(17, true)]
    [InlineData(18, false)]
    public void Rain_inside_the_labels_hours_refuses(int rains, bool refused)
    {
        // Spraying from 10 to 11, and six hours after it. Rain kept at 11 fell from 10 to 11.
        var limits = Limits with { RainFreeHours = 6 };
        Assert.Equal(refused ? [SprayRule.Rain] : [], Assess((h, w) => h == rains ? w with { RainMm = 0.2 } : w, limits)[0].Fails);
        Assert.Equal(refused ? [SprayRule.Rain] : [], Assess((h, w) => h == rains ? w with { RainChancePct = 40 } : w, limits)[0].Fails);
    }

    [Fact]
    public void Drizzle_is_added_up_over_the_hours_that_must_be_dry()
    {
        Assert.Empty(Assess((h, w) => h == 14 ? w with { RainMm = 0.1, RainChancePct = 39 } : w)[0].Fails);
        Assert.Equal([SprayRule.Rain], Assess((h, w) => h is 14 or 20 ? w with { RainMm = 0.1 } : w)[0].Fails);
        // The second is past the label's six hours.
        Assert.Empty(Assess((h, w) => h is 14 or 20 ? w with { RainMm = 0.1 } : w, Limits with { RainFreeHours = 6 })[0].Fails);
    }

    [Theory]
    [InlineData(15.2, 15, 0, "15.2")]
    [InlineData(15.04, 15, 0, "15.04")]
    [InlineData(18.4, 15, 0, "18")]
    [InlineData(2.96, 3, 0, "2.96")]
    [InlineData(2.2, 3, 0, "2")]
    [InlineData(8.04, 8, 1, "8.04")]
    public void A_figure_never_reads_as_the_limit_its_past(double figure, double limit, int decimals, string said) => Assert.Equal(said, SprayRules.Beside(figure, limit, decimals));

    [Fact]
    public void What_is_missing_cant_be_said_and_is_named()
    {
        Assert.Null(Assess((_, w) => w with { GustKmh = null })[0].Suits);
        Assert.Equal(["gusts"], Missing(w => w with { GustKmh = null }));
        Assert.Equal(["humidity"], Missing(w => w with { HumidityPct = null }));
        Assert.Equal(["the chance of rain"], Missing(w => w with { RainChancePct = null }));
        Assert.Equal(["rain"], Missing(w => w with { RainMm = null }));
        Assert.Equal(["wind"], Missing(w => w with { WindKmh = null }));
        Assert.Equal(["temperature"], Missing(w => w with { TemperatureC = null }));
        Assert.Equal(["sunrise and sunset"], Missing(w => w, sun: false));
        Assert.Equal(["the day's highest temperature"], Missing(w => w, Limits with { LabelMaxC = 28 }, max: null));
        Assert.Empty(Missing(w => w, max: null));
    }

    [Fact]
    public void What_is_there_can_still_say_no() => Assert.Equal((false, 0), (Assess((_, w) => w with { GustKmh = null, WindKmh = 30 })[0].Suits, Missing(w => w with { GustKmh = null, WindKmh = 30 }).Length));

    [Fact]
    public void A_forecast_that_ends_too_soon_for_the_rain_cant_say() => Assert.Equal([["rain far enough ahead"], []], new[] { Assess(hours: 35)[0].Missing, Assess(hours: 36)[0].Missing });

    [Fact]
    public void An_hour_that_fails_ends_a_window() => Assert.Equal([new(At(10), At(11)), new(At(13), At(17))], SprayRules.In(Assess((h, w) => h == 12 ? w with { WindKmh = 20 } : w)).Take(2));

    [Fact]
    public void What_stood_in_the_way_most_is_by_day()
    {
        Assert.Equal(SprayRule.Windy, SprayRules.Mostly(Assess((h, w) => w with { WindKmh = 25, TemperatureC = h % 24 == 13 ? 33 : 22 })));
        Assert.Null(SprayRules.Mostly(Assess()));
    }

    [Fact]
    public void Every_rule_has_its_words() => Assert.Equal(Enum.GetValues<SprayRule>().Length, Enum.GetValues<SprayRule>().Select(SprayRules.Word).Distinct().Count());
}
