using Foyer;
using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>The map's sums (docs/adr/0016). Every garden here is invented.</summary>
public sealed class MapGeometryTests
{
    [Fact]
    public void A_turned_beds_corners_are_where_they_should_be()
    {
        // 2 by 1 metres about (300, 200), a quarter turn clockwise: its top left goes to the top right.
        (int, int)[] corners = [.. MapGeometry.Corners(300, 200, 200, 100, 90).Select(c => ((int)Math.Round(c.X), (int)Math.Round(c.Y)))];
        Assert.Equal([(350, 100), (350, 300), (250, 300), (250, 100)], corners);
        Assert.Equal((100, 200), Rounded(MapGeometry.Extent(200, 100, 90)));
        Assert.Equal((212, 212), Rounded(MapGeometry.Extent(200, 100, 45)));
        Assert.Equal((200, 100), Rounded(MapGeometry.Extent(200, 100, 180)));
        static (int, int) Rounded((double Width, double Length) of) => ((int)Math.Round(of.Width), (int)Math.Round(of.Length));
    }

    [Fact]
    public void Everything_goes_by_steps()
    {
        Assert.Equal([340, 345, 0, -5], new[] { 342, 343, 2.4, -2.5 }.Select(MapGeometry.Snap));
        // Turned otherwise under another step, it goes on to the next, and a quarter is from where it is.
        Assert.Equal((30, 15, 110, 20), (MapGeometry.Turn(20, "on", 15), MapGeometry.Turn(20, "back", 15), MapGeometry.Turn(20, "quarter", 15), MapGeometry.Turn(20, "save", 15)));
        Assert.Equal((0, 345, 60, 270), (MapGeometry.Turn(345, "on", 15), MapGeometry.Turn(0, "back", 15), MapGeometry.Turn(30, "on", 30), MapGeometry.Turn(180, "quarter", 45)));
        // An arrow goes on to the next five, that way.
        Assert.Equal((345, 340, 345, 335), (MapGeometry.Nudge(343, 1), MapGeometry.Nudge(343, -1), MapGeometry.Nudge(340, 1), MapGeometry.Nudge(340, -1)));
        Assert.Equal((350, 300), (MapGeometry.Nudge(343, 1, 50), MapGeometry.Nudge(343, -1, 50)));
    }

    [Fact]
    public void A_beds_centre_stays_inside_the_garden()
    {
        Assert.True(MapGeometry.Inside(0, 600, 900, 600));
        Assert.False(MapGeometry.Inside(901, 0, 900, 600));
        Assert.False(MapGeometry.Inside(0, -1, 900, 600));
        Assert.Equal((900, 0), MapGeometry.Keep(1200, -30, 900, 600));
    }

    [Theory]
    [InlineData("2.4 by 1.2 m", 240, 120)]
    [InlineData("2.4m x 1.2m", 240, 120)]
    [InlineData("240 × 120 cm", 240, 120)]
    [InlineData("2 m by 80 cm, against the fence", 200, 80)]
    [InlineData("40 cm pot", 40, null)]
    [InlineData("about 1.5 metres", 150, null)]
    [InlineData("300 mm", 30, null)]
    [InlineData("1,200 mm", null, null)]
    [InlineData("1,200 x 600 mm", null, null)]
    [InlineData("600 x 1,200 mm", null, null)]
    [InlineData("1 200 mm", null, null)]
    [InlineData("2,4 by 1,2 m", null, null)]
    [InlineData("big", null, null)]
    [InlineData("", null, null)]
    [InlineData("30 L pot", null, null)]
    [InlineData("2 months old", null, null)]
    [InlineData("2.4 by 1.2", null, null)]
    [InlineData("8 by 4 ft", null, null)]
    [InlineData("400 m", null, null)]
    [InlineData("1 m high, 40 cm across", null, null)]
    public void Old_size_words_are_read_when_they_can_be(string words, int? width, int? length)
    {
        var read = SizeWords.Read(words);
        Assert.Equal((width, length), (read?.Width, read?.Length));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 2, 20, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static string Line(double? temperature, double? wind, double? rain, double hoursOld = 1) => WeatherLine.Of(new("Mallee Hollow", Climate.Unknown, -30, 150, Now.AddHours(-hoursOld),
        [new(Now.AddMinutes(-20), temperature, null, null, null, null, wind, null, null, null, null, null, true, true), new(Now.AddMinutes(40), 99, null, null, null, null, 99, null, null, null, null, null, true, true)],
        [new(Today, null, null, rain, null, null, true, null, null, false)], [], null, null, "", "", ""), Now, Today);

    [Fact]
    public void The_weathers_line_says_what_is_known()
    {
        Assert.Equal("24° · wind 9 km/h · no rain today", Line(23.6, 9.2, 0));
        Assert.Equal("0° · about 4 mm of rain today", Line(-0.3, null, 4.2));
        Assert.Equal("a little rain today", Line(null, null, 0.4));
        Assert.Equal("", Line(null, null, null));
        Assert.Equal("", Line(24, 9, 0, hoursOld: 25));
    }
}
