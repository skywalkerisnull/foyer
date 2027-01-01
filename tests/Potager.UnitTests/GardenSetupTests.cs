using Potager.Web;

namespace Potager.UnitTests;

public class GardenSetupTests
{
    [Fact]
    public void A_bed_is_what_a_garden_needs_and_a_map_is_if_they_like()
    {
        Assert.Equal([("potager.beds", false, false), ("potager.map", false, true)], GardenSetup.Steps([], 0).Select(s => (s.Id, s.Done, s.IfYouLike)));
        Assert.Equal([(true, "3 are here"), (true, "Back garden, Verge")], GardenSetup.Steps(["Back garden", "Verge"], 3).Select(s => (s.Done, s.Detail)));
        Assert.Equal(Switches.Map, GardenSetup.Steps([], 0)[1].Feature);
    }
}
