using Foyer.Host.Infrastructure;

namespace Foyer.UnitTests;

/// <summary>Addresses between Foyer's own containers aren't there, but for the doors a container has.</summary>
public sealed class InsideAddressesTests
{
    [Theory]
    [InlineData("/_about-people/beta", true, false)]
    [InlineData("/_About-People/beta", true, false)]
    [InlineData("/_models/ask", false, true)]
    [InlineData("/_models/state", false, true)]
    [InlineData("/_models/show", false, true)]
    [InlineData("/_models/other", true, true)]
    [InlineData("/_models/ask/more", true, true)]
    [InlineData("/_foyer/css/foyer.css", false, false)]
    [InlineData("/_foyers", true, true)]
    [InlineData("/_anything", true, true)]
    [InlineData("/_", true, true)]
    [InlineData("/", false, false)]
    [InlineData("/beta/_parts/card", false, false)]
    public void Only_a_containers_own_doors_answer(string path, bool onFront, bool onAParts)
    {
        Assert.Equal(onFront, Pipeline.IsInside(path, front: true));
        Assert.Equal(onAParts, Pipeline.IsInside(path, front: false));
    }
}
