using Potager.Rules;

namespace Potager.UnitTests;

public class WhereaboutsTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private static DateOnly Day(int day) => new(2027, 1, day);
    private static Guid[] On(int day, IReadOnlyList<Stay> stays) => [.. stays.Where(s => s.From <= Day(day) && s.To >= Day(day)).Select(s => s.Bed)];

    [Fact]
    public void One_thats_never_been_moved_is_where_it_is_while_its_in()
    {
        var stays = Whereabouts.Of(A, [], Day(5), Day(20));
        Assert.Equal([], On(4, stays));
        Assert.Equal([A], On(5, stays));
        Assert.Equal([A], On(20, stays));
        Assert.Equal([], On(21, stays));
        Assert.Equal([A], On(28, Whereabouts.Of(A, [], Day(5), null)));
    }

    [Fact]
    public void Moved_it_was_in_both_that_day_and_in_the_first_before()
    {
        var stays = Whereabouts.Of(B, [new(A, Day(10), Day(10))], Day(5), null);
        Assert.Equal([A], On(9, stays));
        Assert.Equal([A, B], On(10, stays));
        Assert.Equal([B], On(11, stays));
    }

    [Fact]
    public void Moved_there_and_back_or_out_of_a_bed_thats_gone()
    {
        var stays = Whereabouts.Of(A, [new(A, Day(10), Day(10)), new(B, Day(15), Day(15))], Day(5), null);
        Assert.Equal([B], On(12, stays));
        Assert.Equal([A], On(16, stays));
        Assert.Equal([], On(8, Whereabouts.Of(B, [new(null, Day(10), Day(10))], Day(5), null)));
        // Its start was put at a later day than its move.
        Assert.Equal([B], On(13, Whereabouts.Of(B, [new(A, Day(10), Day(10))], Day(12), null)));
        Assert.Equal([], On(11, Whereabouts.Of(B, [new(A, Day(10), Day(10))], Day(12), null)));
    }

    [Fact]
    public void Moved_nobody_knows_when_it_was_in_both_all_the_while()
    {
        var stays = Whereabouts.Of(B, [new(A, Day(7), Day(12))], Day(5), null);
        Assert.Equal([A], On(6, stays));
        Assert.Equal([A, B], On(7, stays));
        Assert.Equal([A, B], On(12, stays));
        Assert.Equal([B], On(13, stays));
        // Finished before it was written down.
        Assert.Equal([], On(11, Whereabouts.Of(B, [new(A, Day(7), Day(12))], Day(5), Day(10))));
    }
}
