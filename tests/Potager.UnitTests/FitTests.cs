using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>How many go in, and where there's room. Beds and spacings are invented.</summary>
public sealed class FitTests
{
    [Fact]
    public void A_block_fits_by_its_spacing_both_ways()
    {
        Assert.Equal(32, Fit.Count(120, 60, round: false, rows: false, 15, null));
        Assert.Equal(8, Fit.Count(119, 74, round: false, rows: false, 25, 99));
    }

    [Fact]
    public void Rows_run_the_long_way()
    {
        // Two rows 30 apart, 24 along each at 5.
        Assert.Equal(48, Fit.Count(120, 60, round: false, rows: true, 5, 30));
        Assert.Equal(48, Fit.Count(60, 120, round: false, rows: true, 5, 30));
    }

    /// <summary>Plants stand closer in a row than the rows do: how close isn't a guess at how far. Peas 5 apart in 130 by 80 aren't 416.</summary>
    [Fact]
    public void Rows_nobody_has_said_the_distance_of_give_no_number()
    {
        Assert.Null(Fit.Count(130, 80, round: false, rows: true, 5, null));
        Assert.Null(Fit.Count(130, 80, round: false, rows: true, 5, 0));
        Assert.Null(Fit.Count(40, 40, round: true, rows: true, 5, null));
        // Too narrow for a second row at any distance, it's one row.
        Assert.Equal(8, Fit.Count(120, 25, round: false, rows: true, 15, null));
    }

    [Fact]
    public void A_pot_fits_by_its_area() => Assert.Equal(5, Fit.Count(40, 40, round: true, rows: false, 15, null));

    [Fact]
    public void There_is_always_room_for_one()
    {
        Assert.Equal(1, Fit.Count(30, 30, round: true, rows: false, 90, null));
        Assert.Equal(1, Fit.Count(30, 30, round: false, rows: true, 90, 120));
    }

    [Fact]
    public void No_spacing_no_number()
    {
        Assert.Null(Fit.Count(120, 60, false, false, null, 30));
        Assert.Null(Fit.Count(120, 60, false, false, 0, null));
        Assert.Null(Fit.Count(0, 0, false, false, 15, null));
        // More than anyone counts, or a planting can say.
        Assert.Null(Fit.Count(5000, 5000, false, false, 5, null));
        Assert.Null(Fit.Count(5000, 5000, round: true, false, 1, null));
        Assert.Equal(10_000, Fit.Count(1000, 1000, false, false, 10, null));
    }
}

public sealed class ClearSpaceTests
{
    [Fact]
    public void The_largest_clear_spaces_come_first()
    {
        // 2.4 by 1.2 m with something 80 cm wide in the middle of the top half.
        var clear = ClearSpace.In(240, 120, false, [new(80, 0, 80, 60)]);
        Assert.Equal([new Plot(0, 60, 240, 60), new(0, 0, 80, 60), new(160, 0, 80, 60)], clear);
        // A strip too narrow for anything isn't a space.
        Assert.Equal([new Plot(0, 0, 100, 120)], ClearSpace.In(240, 120, false, [new(100, 0, 130, 120)]));
        Assert.Empty(ClearSpace.In(240, 120, false, [new(0, 0, 240, 120)]));
        // An odd ten centimetres belongs to the last square.
        Assert.Equal([new Plot(100, 0, 145, 123)], ClearSpace.In(245, 123, false, [new(0, 0, 100, 123)]));
    }

    [Fact]
    public void A_space_is_the_largest_there_is_whatever_is_in_the_way()
    {
        // Checked against every rectangle there could be.
        var random = new Random(7);
        for (var i = 0; i < 300; i++)
        {
            Plot[] taken = [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => new Plot(random.Next(0, 8) * 10, random.Next(0, 6) * 10, random.Next(1, 5) * 10, random.Next(1, 4) * 10))];
            var largest = 0;
            for (var x = 0; x < 10; x++) for (var y = 0; y < 8; y++) for (var w = 2; x + w <= 10; w++) for (var l = 2; y + l <= 8; l++)
                if (!taken.Any(t => t.Overlaps(new(x * 10, y * 10, w * 10, l * 10)))) largest = Math.Max(largest, w * l * 100);
            var found = ClearSpace.In(100, 80, false, taken);
            Assert.Equal(largest, found.Count == 0 ? 0 : found[0].Width * found[0].Length);
            Assert.All(found, f => Assert.DoesNotContain(taken.Concat(found.Where(o => o != f)), o => o.Overlaps(f)));
        }
    }

    [Fact]
    public void A_space_is_named_by_the_compass()
    {
        Plot top = new(0, 0, 240, 40), left = new(0, 0, 60, 120), corner = new(180, 80, 60, 40);
        Assert.Equal("north end", ClearSpace.Where(top, 240, 120, 0));
        Assert.Equal("west end", ClearSpace.Where(left, 240, 120, 0));
        Assert.Equal("south-east corner", ClearSpace.Where(corner, 240, 120, 0));
        Assert.Equal("middle", ClearSpace.Where(new(100, 40, 40, 40), 240, 120, 0));
        // The bed turned a quarter, so its top faces east.
        Assert.Equal("east end", ClearSpace.Where(top, 240, 120, 90));
        Assert.Equal("north end", ClearSpace.Where(left, 240, 120, 90));
        Assert.Equal("south-west corner", ClearSpace.Where(corner, 240, 120, 90));
        Assert.Equal("all of it", ClearSpace.Where(new(0, 0, 240, 120), 240, 120, 45));
        // Not on the map, nobody knows which way it faces.
        Assert.Equal(("top end", "bottom right corner"), (ClearSpace.Where(top, 240, 120, null), ClearSpace.Where(corner, 240, 120, null)));
    }

    [Fact]
    public void A_planting_with_no_place_takes_none()
    {
        Assert.Equal([new Plot(0, 0, 240, 120)], ClearSpace.In(240, 120, false, []));
        Assert.Equal([new Plot(0, 0, 40, 40)], ClearSpace.In(40, 40, true, []));
        Assert.Empty(ClearSpace.In(40, 40, true, [new(0, 0, 40, 40)]));
    }

    [Fact]
    public void Half_a_small_box_is_still_room()
    {
        Assert.Equal([new Plot(25, 0, 22, 47)], ClearSpace.In(47, 47, false, [new(0, 0, 24, 47)]));
        Assert.Empty(ClearSpace.In(47, 47, false, [new(0, 0, 35, 47)]));
    }
}
