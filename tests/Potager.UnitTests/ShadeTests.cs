using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>Shade at midday. Every garden here is invented.</summary>
public sealed class ShadeTests
{
    private const double South = -27.5;
    private static readonly DateOnly Winter = new(2026, 6, 21), Summer = new(2026, 12, 21);

    [Fact]
    public void At_midwinter_a_two_metre_trellis_throws_two_and_a_half_metres() => Assert.Equal(247, Shade.Of(200, South, Winter, 0).Length, 1.0);

    [Fact]
    public void At_midsummer_fifteen_centimetres() => Assert.Equal(15, Shade.Of(200, South, Summer, 0).Length, 1.0);

    [Fact]
    public void South_of_the_tropic_shadows_fall_south_the_whole_year()
    {
        for (var day = new DateOnly(2026, 1, 1); day.Year == 2026; day = day.AddDays(7)) Assert.True(Shade.South(South, day) > 0, day.ToString("O"));
        // Down a map with north at its top.
        var s = Shade.Of(100, South, Winter, 0);
        Assert.Equal((0, 123), ((int)Math.Round(s.AcrossCm), (int)Math.Round(s.DownCm)));
    }

    [Fact]
    public void North_of_it_they_fall_north()
    {
        Assert.True(Shade.South(40, Summer) < 0);
        // In the tropics it's by the time of year.
        Assert.True(Shade.South(-12, Winter) > 0);
        Assert.True(Shade.South(-12, Summer) < 0);
        Assert.Equal((new DateOnly(2026, 6, 21), new DateOnly(2026, 12, 21)), (Shade.Midwinter(South, 2026), Shade.Midwinter(40, 2026)));
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(90, 1, 0)]
    [InlineData(180, 0, -1)]
    [InlineData(270, -1, 0)]
    public void It_follows_the_maps_north(int north, int across, int down)
    {
        var s = Shade.Of(100, South, Winter, north);
        Assert.Equal((across, down), (Math.Sign(Math.Round(s.AcrossCm)), Math.Sign(Math.Round(s.DownCm))));
    }

    [Fact]
    public void A_sun_on_the_horizon_doesnt_shade_the_country() => Assert.Equal(1000, Shade.Of(100, 70, Summer, 0).Length, 1.0);

    [Fact]
    public void A_bare_trellis_shades_nothing_and_a_wall_always_does()
    {
        Assert.Equal(0, Shade.Height(180, false, []));
        Assert.Equal(180, Shade.Height(180, true, []));
        // As high as what climbs it, and no higher than it goes.
        Assert.Equal(90, Shade.Height(180, false, [90, 45]));
        Assert.Equal(180, Shade.Height(180, false, [250]));
        Assert.Equal(180, Shade.Height(180, false, [90, 200]));
    }

    [Fact]
    public void Whats_in_it_is_behind_the_line_and_no_further_than_it_reaches()
    {
        var (line, shadow) = (new Line(100, 100, 300, 100), new Shadow(0, 124));
        Assert.True(Shade.Holds(line, shadow, 200, 150));
        Assert.False(Shade.Holds(line, shadow, 200, 230));
        Assert.False(Shade.Holds(line, shadow, 200, 90));
        Assert.False(Shade.Holds(line, shadow, 320, 150));
        Assert.True(Shade.Holds(new(300, 100, 100, 100), shadow, 200, 150));
        // End on to the sun.
        Assert.False(Shade.Holds(new(100, 100, 100, 300), shadow, 100, 200));
        Assert.False(Shade.Holds(new(100, 100, 100, 300), shadow, 130, 200));
        // A teepee is about half a metre across.
        Assert.True(Shade.Holds(new(200, 100, 200, 100), shadow, 220, 150));
        Assert.False(Shade.Holds(new(200, 100, 200, 100), shadow, 230, 150));
        Assert.False(Shade.Holds(line, default, 200, 100));
    }

    [Fact]
    public void A_climber_shades_nothing_till_its_planted_out_then_more_as_it_grows()
    {
        var (planted, ready) = (new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 10));
        Assert.Equal(0, Shade.Grown(180, planted, ready, planted.AddDays(-1)));
        Assert.Equal(0, Shade.Grown(180, planted, ready, planted));
        Assert.Equal(90, Shade.Grown(180, planted, ready, planted.AddDays(35)));
        Assert.Equal(180, Shade.Grown(180, planted, ready, ready.AddDays(30)));
        // Nobody knows how long it takes.
        Assert.Equal(180, Shade.Grown(180, planted, null, planted));
    }
}
