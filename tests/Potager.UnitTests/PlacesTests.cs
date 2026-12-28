using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.UnitTests;

/// <summary>What "Where" offers.</summary>
public sealed class PlacesTests
{
    private static readonly Bed Free = new() { Id = "a", Name = "Box 1", WidthCm = 240, LengthCm = 120 };
    private static readonly Bed Part = new() { Id = "b", Name = "Box 2", WidthCm = 240, LengthCm = 120, Growing = { new Growing { PlantName = "Basil", Patch = new() { WidthCm = 120, LengthCm = 120 } } } };
    private static readonly Bed Somewhere = new() { Id = "c", Name = "Box 3", WidthCm = 240, LengthCm = 120, Growing = { new Growing { PlantName = "Basil" } } };
    private static readonly FreeSpace[] Spaces =
    [
        new() { BedId = "a", Where = "all of it", Patch = new() { WidthCm = 240, LengthCm = 120 } }, new() { BedId = "b", Where = "east end", Patch = new() { XCm = 120, WidthCm = 120, LengthCm = 120 } },
        new() { BedId = "c", Where = "all of it", Patch = new() { WidthCm = 240, LengthCm = 120 } },
    ];

    [Fact]
    public void The_likeliest_is_first()
    {
        Assert.Equal([("a:all", "All of Box 1, 2.4 × 1.2 m"), ("a", "Box 1, somewhere in it")], Places.In(Free, Spaces));
        Assert.Equal([("b:120:0:120:120", "Box 2, east end, 1.2 × 1.2 m"), ("b", "Box 2, somewhere in it"), ("b:all", "All of Box 2, 2.4 × 1.2 m")], Places.In(Part, Spaces));
        // Nobody knows where the basil is, so all of it isn't assumed.
        Assert.Equal("c", Places.In(Somewhere, Spaces)[0].Value);
        // Not measured, or all one place.
        Assert.Equal([("d", "Pot (free)")], Places.In(new() { Id = "d", Name = "Pot" }, Spaces));
        Assert.Equal([("d", "Pot (free)")], Places.In(new() { Id = "d", Name = "Pot", Shape = BedShape.Round, WidthCm = 40, LengthCm = 40 }, Spaces));
    }

    [Fact]
    public void A_spot_is_the_clear_space_its_in()
    {
        Assert.Equal("b:120:0:120:120", Places.First(Part, Spaces, 200, 60));
        Assert.Equal("b", Places.First(Part, Spaces, 60, 60));
        Assert.Equal("a:all", Places.First(Free, Spaces, 60, 60));
        Assert.Equal("c", Places.First(Somewhere, Spaces, 60, 60));
        Assert.Null(Places.First(null, Spaces, 60, 60));
    }

    [Fact]
    public void A_choice_is_read_back_as_it_was_offered()
    {
        Bed[] beds = [Free, Part];
        foreach (var (value, _) in beds.SelectMany(b => Places.In(b, Spaces))) Assert.Equal(value, Places.Value(beds.Single(b => b.Id == Places.BedOf(value)), Places.Read(value, beds)));
        Assert.Null(Places.Read("a", beds));
        Assert.Null(Places.Read(null, beds));
        // Not one that was offered: no bed has it.
        Assert.Equal(-1, Places.Read("a:x", beds)!.WidthCm);
        Assert.Equal(-1, Places.Read("a:0:0:x:10", beds)!.WidthCm);
    }
}
