using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>More beds like one that's there. The sizes and the garden are invented.</summary>
public sealed class CopiesTests
{
    [Fact]
    public void Each_gets_the_next_number_thats_free()
    {
        Assert.Equal(["Small box 2", "Small box 3"], Copies.Names("Small box", new HashSet<string>(["small box"]), 2));
        Assert.Equal(["Small box 2", "Small box 4"], Copies.Names("Small box 1", new HashSet<string>(["small box 1", "small box 3"]), 2));
        Assert.Equal(["Box5"], Copies.Names("Box4", new HashSet<string>(["box4"]), 1));
        Assert.Equal(["Herbs 1a 2"], Copies.Names("Herbs 1a", new HashSet<string>(["herbs 1a"]), 1));
        Assert.Equal(new string('a', 58) + " 2", Assert.Single(Copies.Names(new string('a', 60), new HashSet<string>(), 1)));
    }

    [Fact]
    public void They_go_beside_it_in_a_row_and_never_on_anything()
    {
        var box = new Rect(200, 200, 45, 45, 0);
        Assert.Equal([(255, 200), (310, 200), (365, 200)], Copies.Places(box, [box], 1000, 800, 3));
        // Past what's in the way, and on the next row once the garden's edge is reached.
        Assert.Equal([(310, 200), (145, 200), (90, 200), (35, 200)], Copies.Places(box, [box, new(255, 200, 30, 30, 0)], 340, 800, 4));
        Assert.Equal([(145, 200), (90, 200), (35, 200), (200, 255), (145, 255)], Copies.Places(box, [box], 250, 800, 5));
        // Turned, they go along its own line.
        Assert.Equal([(200, 300)], Copies.Places(new(200, 200, 90, 180, 90), [], 300, 800, 1).Take(1));
    }

    [Theory]
    [InlineData(0), InlineData(15), InlineData(45), InlineData(90), InlineData(330)]
    public void Nine_more_of_a_turned_box_lie_clear_of_each_other_and_inside(int turn)
    {
        var box = new Rect(300, 300, 180, 90, turn);
        var places = Copies.Places(box, [box], 1000, 800, 6);
        Assert.Equal(6, places.Count);
        Rect[] all = [box, .. places.Select(p => box with { X = p.X, Y = p.Y })];
        for (var i = 0; i < all.Length; i++)
        {
            Assert.All(MapGeometry.Corners(all[i].X, all[i].Y, 180, 90, turn), c => Assert.True(c.X >= 0 && c.Y >= 0 && c.X <= 1000 && c.Y <= 800));
            for (var j = 0; j < i; j++) Assert.False(MapGeometry.Overlap(all[i], all[j]), $"{all[i]} {all[j]}");
        }
    }

    [Fact]
    public void Only_as_many_as_there_is_room_for() => Assert.Equal(3, Copies.Places(new(50, 50, 90, 90, 0), [new(50, 50, 90, 90, 0)], 200, 200, 20).Count);

    [Fact]
    public void A_new_one_has_a_name_and_a_clear_place_of_its_own()
    {
        Assert.Equal("Pot 1", Copies.Next("Pot", new HashSet<string>()));
        Assert.Equal("Pot 2", Copies.Next("Pot", new HashSet<string>(["pot 1", "pot 3"])));
        Assert.Equal((450, 350), Copies.Clear(180, 90, [], 900, 700));
        // Whatever's in the middle, it isn't put on top of it.
        List<Rect> there = [new(450, 350, 180, 90, 30)];
        for (var i = 0; i < 9; i++)
        {
            var (x, y) = Copies.Clear(45, 45, there, 900, 700);
            var box = new Rect(x, y, 45, 45, 0);
            Assert.DoesNotContain(there, t => MapGeometry.Overlap(t, box));
            there.Add(box);
        }

        Assert.Equal((100, 100), Copies.Clear(300, 300, [], 200, 200));
    }

    [Theory]
    [InlineData("Box 7", "7"), InlineData("Small box 12", "12"), InlineData("herbs", "H"), InlineData("", "")]
    public void A_small_one_is_told_by_its_number(string name, string shown) => Assert.Equal(shown, Copies.Number(name));
}
