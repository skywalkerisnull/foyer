using Foyer.Contracts.Home.V1;
using Foyer.Host.Moving;
using Thing = Foyer.Contracts.Home.V1.MovingThing;
using Way = Foyer.Contracts.Home.V1.MovingWay;

namespace Foyer.UnitTests;

public class MovingPartsTests
{
    [Fact]
    public void Things_of_a_room_are_together_whoever_typed_it()
    {
        var rooms = MoveRules.Rooms(
        [
            new Thing { Name = "Plumber", Room = "People you call", Kept = true }, new Thing { Name = "Toaster", Room = "kitchen " }, new Thing { Name = "Ladder" },
            new Thing { Name = "Fridge", Room = "Kitchen", Said = Way.Comes }, new Thing { Name = "Gutters", Room = "Garden", Guess = Way.Stays },
        ]);
        Assert.Equal(["Garden", "kitchen", "Not in a room", "People you call"], rooms.Select(r => r.Name));
        Assert.Equal(["Fridge", "Toaster"], rooms[1].Things.Select(t => t.Name));
        // A guess is still to be looked at.
        Assert.Equal([1, 1, 1, 1], rooms.Select(r => r.Left));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Mise", "Mise")]
    [InlineData("Mise,Potager", "Mise and Potager")]
    [InlineData("Mise,Potager,Tablinum", "Mise, Potager and Tablinum")]
    public void Names_in_a_sentence(string names, string said) => Assert.Equal(said, MoveRules.List(names.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public async Task A_name_that_is_taken_says_which_home_it_is_from()
    {
        HashSet<string> taken = ["Bed", "Bed (Gullhaven)"];
        Assert.Equal("Bed (Gullhaven 2)", await MovingParts.NameAgainAsync("Bed", "Gullhaven", 60, n => Task.FromResult(taken.Contains(n))));
        Assert.Equal("Pot", await MovingParts.NameAgainAsync("Pot", "Gullhaven", 60, n => Task.FromResult(taken.Contains(n))));
        var longest = new string('x', 60);
        var next = await MovingParts.NameAgainAsync(longest, new string('y', 80), 60, n => Task.FromResult(n == longest));
        Assert.InRange(next.Length, 30, 60);
        Assert.NotEqual(longest, next);
    }
}
