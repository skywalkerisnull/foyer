namespace Foyer.UnitTests;

/// <summary>What containers say to each other when something changed: who, which home, which kind, and nothing of what it was.</summary>
public class ContainersSignalTests
{
    private static readonly Guid Home = Guid.Parse("0199e000-0000-7000-8000-0000000000aa");

    [Theory, InlineData(""), InlineData("home.settings")]
    public void What_is_said_is_read_as_it_was_meant(string what) =>
        Assert.Equal(("me", Home, what), ContainersSignal.Read(ContainersSignal.Said("me", Home, what)));

    /// <summary>What's the installation's own is no home's, and is still said.</summary>
    [Fact]
    public void What_is_no_homes_says_what_it_is() => Assert.Equal(("me", null, "parts.stopped"), ContainersSignal.Read(ContainersSignal.Said("me", null, "parts.stopped")));

    /// <summary>From a version that had one home, or from one that says more than this one knows: it may be anybody's, or anything.</summary>
    [Fact]
    public void What_isnt_understood_counts_for_all()
    {
        Assert.Equal(("me", null, ""), ContainersSignal.Read(ContainersSignal.Said("me", null)));
        Assert.Equal(("me:not-a-home", null, ""), ContainersSignal.Read("me:not-a-home"));
        Assert.Equal(("me", Home, ""), ContainersSignal.Read($"me:{Home:N}:a:b"));
    }
}
