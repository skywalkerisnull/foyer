using Potager.Rules;
using Potager.Web;

namespace Potager.UnitTests;

public sealed class PlantersTests
{
    [Fact]
    public void The_list_is_as_its_makers_page_has_it_to_the_centimetre() => Assert.Equal(
        [("1665 mm", "865 mm", 140), ("1265 mm", "465 mm", 53), ("800 mm", "800 mm", 70), ("470 mm", "470 mm", 18)],
        new[] { ("1665 mm", "865 mm", 140), ("1265 mm", "465 mm", 53), ("800 mm", "800 mm", 70), ("470 mm", "470 mm", 18) }.Where((said, i) => (Numbers.Size(said.Item1), Numbers.Size(said.Item2), said.Item3) == (Planters.Known[i].WidthCm, Planters.Known[i].LengthCm, Planters.Known[i].Litres)));

    [Fact]
    public void An_estimate_is_round_and_near()
    {
        Assert.Equal([140, 150, 20, 20, 5], new[] { (167, 87), (180, 90), (47, 47), (45, 45), (10, 10) }.Select(b => Planters.About(b.Item1, b.Item2)));
        Assert.Equal(70, Planters.About(100, 100, round: true));
        Assert.Null(Planters.About(0, 90));
    }

    [Fact]
    public void Whats_typed_goes_before_the_estimate()
    {
        Assert.Equal([120, 140, 0, -1, 0], new[] { ("120", true), ("", true), ("", false), ("lots", true), (null, false) }.Select(b => Numbers.Litres(b.Item1, b.Item2, 167, 87, false)));
        Assert.Equal(0, Numbers.Litres("", true, 0, 0, false));
    }
}
