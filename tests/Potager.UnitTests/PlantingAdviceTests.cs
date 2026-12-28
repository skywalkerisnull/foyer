using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.UnitTests;

public class PlantingAdviceTests
{
    private static DateOnly D(string day) => DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);
    // An invented town: frost from 20 May to 10 September.
    private static PlantingWeather Weather(double? soil = null, int below = 2, params (string Day, double Min)[] nights) => new(new(2000, 5, 20), new(2000, 9, 10), [.. nights.Select(n => (D(n.Day), n.Min))], soil, below);
    private static readonly ToPlant Tomatoes = new(new(8, 12), Frost.Tender, Start.Tray, 90), Beans = new(new(8, 1), Frost.Tender, Start.Direct, 60, 16);
    private static (Advice, string) For(ToPlant plant, string today, PlantingWeather? weather = null) => PlantingAdvice.For(plant, weather ?? PlantingWeather.None, D(today), 42) is { } a ? (a.Advice, a.Why) : default;

    [Fact]
    public void A_closed_window_is_soon_within_the_homes_weeks_and_wait_beyond()
    {
        ToPlant peas = new(new(4, 9), Frost.Light, Start.Direct);
        Assert.Equal((Advice.Soon, "From 1 April"), For(peas, "2027-02-18"));
        Assert.Equal((Advice.Wait, "From 1 April"), For(peas, "2027-02-17"));
        Assert.Equal(D("2027-04-01"), PlantingAdvice.For(peas, PlantingWeather.None, D("2026-12-28"), 42)!.OpensOn);
        Assert.Equal(Advice.Wait, PlantingAdvice.For(peas, PlantingWeather.None, D("2027-02-18"), 7)!.Advice);
        Assert.Null(PlantingAdvice.For(peas with { Window = null }, PlantingWeather.None, D("2027-02-18"), 42));
    }

    [Fact]
    public void A_likely_frost_this_week_holds_back_whats_tender()
    {
        var cold = Weather(nights: [("2026-10-01", 9), ("2026-10-03", 1.4), ("2026-10-04", -1)]);
        Assert.Equal((Advice.Wait, "Frost's likely on Saturday (about 1°)."), For(Beans, "2026-10-01", cold));
        Assert.Equal((Advice.NowUnderCover, "Start it in a tray under cover: frost's likely on Saturday (about 1°)."), For(Tomatoes, "2026-10-01", cold));
        // At two degrees it isn't one.
        Assert.Equal(Advice.Now, For(Beans, "2026-10-01", Weather(nights: [("2026-10-03", 2)])).Item1);
    }

    [Fact]
    public void Inside_the_usual_frost_season_a_tray_is_under_cover_and_the_rest_wait()
    {
        Assert.Equal((Advice.NowUnderCover, "Start it in a tray under cover, and plant out after about 10 September, when frost usually ends."), For(Tomatoes, "2026-08-05", Weather()));
        Assert.Equal((Advice.Wait, "Frost usually ends here about 10 September."), For(Beans, "2026-09-10", Weather()));
        Assert.Equal((Advice.Now, "Until 31 January"), For(Beans, "2026-09-11", Weather()));
    }

    [Fact]
    public void A_frost_season_over_the_new_year_is_one_season()
    {
        PlantingWeather north = new(new(2000, 11, 5), new(2000, 3, 20), [], null, 2);
        ToPlant always = Beans with { Window = new(1, 12), Days = 30 };
        Assert.Equal([Advice.Wait, Advice.Wait, Advice.Now], new[] { "2026-12-25", "2027-02-01", "2027-05-01" }.Select(d => For(always, d, north).Item1));
    }

    [Fact]
    public void Too_late_to_ripen_before_the_first_frost()
    {
        ToPlant pumpkins = new(new(8, 2), Frost.Tender, Start.Direct, 120);
        Assert.Equal((Advice.Wait, "Too late this season: it needs 120 days, and frost usually comes about 20 May."), For(pumpkins, "2027-01-21", Weather()));
        Assert.Equal(Advice.Now, For(pumpkins, "2027-01-20", Weather()).Item1);
        // The first day of the year's frost is a leap day, and next year has none.
        Assert.Equal(Advice.Now, For(pumpkins, "2026-10-01", Weather() with { FirstFrost = new(2024, 2, 29), LastFrost = new(2024, 3, 30) }).Item1);
    }

    [Fact]
    public void A_hard_frost_holds_back_what_takes_a_light_one()
    {
        ToPlant peas = new(new(4, 9), Frost.Light, Start.Direct);
        Assert.Equal((Advice.Wait, "A hard frost's likely tomorrow (about −1°)."), For(peas, "2026-07-01", Weather(nights: ("2026-07-02", -1))));
        Assert.Equal(Advice.Now, For(peas, "2026-07-01", Weather(nights: ("2026-07-02", 0.5))).Item1);
        Assert.Equal(Advice.Now, For(peas with { Start = Start.Tray }, "2026-07-01", Weather(nights: ("2026-07-02", -1))).Item1);
    }

    [Theory]
    [InlineData(Frost.Hardy)]
    [InlineData(Frost.Unspecified)]
    public void Hardy_things_are_never_held_back(Frost frost) => Assert.Equal((Advice.Now, "All year"), For(new(new(1, 12), frost, Start.Seedling, 300), "2026-07-01", Weather(nights: ("2026-07-02", -6))));

    [Fact]
    public void Cold_soil_holds_back_whats_sown_where_it_grows()
    {
        Assert.Equal((Advice.Wait, "The soil's about 11°, and it wants 16°."), For(Beans, "2026-10-01", Weather(soil: 11.2)));
        Assert.Equal(Advice.Now, For(Beans, "2026-10-01", Weather(soil: 16)).Item1);
        Assert.Equal(Advice.Now, For(Beans with { Start = Start.Seedling }, "2026-10-01", Weather(soil: 11)).Item1);
    }

    [Fact]
    public void A_colder_garden_is_more_careful()
    {
        Assert.Equal(Advice.Now, For(Beans, "2026-10-01", Weather(nights: ("2026-10-03", 3))).Item1);
        Assert.Equal(Advice.Wait, For(Beans, "2026-10-01", Weather(below: 4, nights: ("2026-10-03", 3))).Item1);
        ToPlant peas = new(new(1, 12), Frost.Light, Start.Direct);
        Assert.Equal(Advice.Wait, For(peas, "2026-10-01", Weather(below: 4, nights: ("2026-10-03", 2))).Item1);
    }

    [Fact]
    public void With_no_usual_dates_it_says_only_what_the_forecast_does()
    {
        var cold = PlantingWeather.None with { Nights = [(D("2026-08-06"), 0)] };
        Assert.Equal(Advice.Wait, For(Beans, "2026-08-05", cold).Item1);
        Assert.Equal((Advice.Now, "Until 31 January"), For(Beans, "2026-08-05"));
    }

    [Fact]
    public void Its_last_weeks_are_said() => Assert.Equal((Advice.Now, "Last weeks: until 31 December"), For(Tomatoes, "2026-12-28", Weather()));

    [Fact]
    public void Sowing_again_comes_round_by_the_plants_days()
    {
        SowingWindow year = new(1, 12);
        Assert.Null(Succession.Due(year, 10, D("2026-12-01"), null, D("2026-12-10")));
        Assert.Equal(10, Succession.Due(year, 10, D("2026-12-01"), null, D("2026-12-11"))?.Ago);
        Assert.Equal("Sow again: the last lot went in 10 days ago", Succession.Says(10));
        Assert.Null(Succession.Due(year, null, D("2026-12-01"), null, D("2026-12-11")));
        Assert.Null(Succession.Due(year, 10, null, null, D("2026-12-11")));
        // Three turns gone by: it isn't one of a run any more.
        Assert.Equal(40, Succession.Due(year, 10, D("2026-12-01"), null, D("2027-01-10"))?.Ago);
        Assert.Null(Succession.Due(year, 10, D("2026-12-01"), D("2027-01-05"), D("2027-01-15")));
    }

    [Fact]
    public void Not_after_the_window_closes_nor_from_another_year()
    {
        SowingWindow corn = new(11, 1);
        Assert.Equal(11, Succession.Due(corn, 10, D("2026-12-28"), null, D("2027-01-08"))?.Ago);
        Assert.Null(Succession.Due(corn, 10, D("2027-01-25"), null, D("2027-02-10")));
        Assert.Null(Succession.Due(corn, 10, D("2026-01-20"), null, D("2026-11-10")));
    }

    [Fact]
    public void Ticked_without_planting_waits_another_turn()
    {
        SowingWindow year = new(1, 12);
        Assert.Null(Succession.Due(year, 10, D("2026-12-01"), D("2026-12-12"), D("2026-12-21")));
        Assert.Equal(21, Succession.Due(year, 10, D("2026-12-01"), D("2026-12-12"), D("2026-12-22"))?.Ago);
    }
}
