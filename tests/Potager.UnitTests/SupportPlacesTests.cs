using Potager.Rules;

namespace Potager.UnitTests;

public sealed class SupportPlacesTests
{
    private static (int, int, int, int) Whole(Line l) => ((int)Math.Round(l.X1), (int)Math.Round(l.Y1), (int)Math.Round(l.X2), (int)Math.Round(l.Y2));

    [Fact]
    public void The_north_edge_is_the_one_that_faces_north()
    {
        Assert.Equal(Side.Top, SupportPlaces.Facing(0, 0));
        // A map with east at its top has north on its left.
        Assert.Equal(Side.Left, SupportPlaces.Facing(0, 90));
        Assert.Equal(Side.Bottom, SupportPlaces.Facing(0, 180));
        Assert.Equal(Side.Right, SupportPlaces.Facing(1, 30));
    }

    [Fact]
    public void However_its_turned_every_way_has_a_side_of_its_own()
    {
        for (var up = 0; up < 360; up++)
        {
            Assert.Equal([0, 1, 2, 3], ((Side[])[Side.Top, Side.Right, Side.Bottom, Side.Left]).Select(s => SupportPlaces.Faces(s, up)).Order());
            for (var way = 0; way < 4; way++) Assert.Equal(way, SupportPlaces.Faces(SupportPlaces.Facing(way, up), up));
        }
    }

    [Fact]
    public void It_goes_along_the_side_and_turns_with_the_bed()
    {
        Assert.Equal((200, 150, 400, 150), Whole(SupportPlaces.On(new(300, 200, 200, 100, 0), false, Side.Top)));
        Assert.Equal((350, 100, 350, 300), Whole(SupportPlaces.On(new(300, 200, 200, 100, 90), false, Side.Top)));
        // Down the middle is the long way.
        Assert.Equal((200, 200, 400, 200), Whole(SupportPlaces.On(new(300, 200, 200, 100, 0), false, Side.Middle)));
        Assert.Equal((300, 100, 300, 300), Whole(SupportPlaces.On(new(300, 200, 100, 200, 0), false, Side.Middle)));
        Assert.Equal(0, SupportPlaces.On(new(300, 200, 40, 40, 0), true, Side.Middle).Length);
    }
}
