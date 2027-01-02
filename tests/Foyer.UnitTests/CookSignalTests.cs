using Mise.Server.Cooking;

namespace Foyer.UnitTests;

/// <summary>What Mise's containers say to each other of a cook or a timer.</summary>
public class CookSignalTests
{
    private static readonly Guid One = Guid.Parse("0199e000-0000-7000-8000-0000000000aa");

    [Fact]
    public void What_is_written_is_read_back()
    {
        Assert.Equal(("cook", One, 12L), CookSignal.Written(CookSignal.Written("cook", One, 12)));
        Assert.Equal(("timers", One, 638L), CookSignal.Written(CookSignal.Written("timers", One, 638)));
        Assert.Equal(("timers", null, 638L), CookSignal.Written(CookSignal.Written("timers", null, 638)));
    }

    /// <summary>From a version that says something else: then anything may have changed.</summary>
    [Theory, InlineData(""), InlineData("cook..3"), InlineData("cook.not-one.3"), InlineData("timers.x.3"), InlineData("cook.0199e0000000700080000000000000aa.-1"), InlineData("else.0199e0000000700080000000000000aa.1"), InlineData("cook.0199e0000000700080000000000000aa.1.2")]
    public void What_isnt_understood_is_nothing(string said) => Assert.Null(CookSignal.Written(said));
}
