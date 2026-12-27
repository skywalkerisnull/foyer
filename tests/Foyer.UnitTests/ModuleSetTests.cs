using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

public class ModuleSetTests
{
    private static ModuleSet Of(params (string, string)[] settings) =>
        new([new Alpha(), new Beta()], new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create<string, string?>(s.Item1, s.Item2))).Build());

    [Fact]
    public void Nothing_said_runs_everything_here()
    {
        var all = Of();
        Assert.True(all.IsFront);
        Assert.Equal(["alpha", "beta"], all.Here.Select(m => m.Info.Id));
    }

    [Fact]
    public void A_part_elsewhere_is_installed_but_not_here()
    {
        var front = Of(("Remote:beta", "http://beta:8080"));
        Assert.Equal(["alpha"], front.Here.Select(m => m.Info.Id));
        Assert.True(front.IsInstalled("beta"));
    }

    [Fact]
    public void One_part_alone()
    {
        var one = Of(("Modules", "alpha"));
        Assert.False(one.IsFront);
        Assert.Equal(["alpha"], one.Here.Select(m => m.Info.Id));
        Assert.False(one.IsInstalled("beta"));
    }

    [Theory]
    [InlineData("Modules", "foyer,alhpa", "no part called 'alhpa'")]
    [InlineData("Remote:gamma", "http://x", "no part called 'gamma'")]
    public void A_name_that_isnt_a_part_stops_it_starting(string key, string value, string said) => Assert.Contains(said, Assert.Throws<InvalidOperationException>(() => Of((key, value))).Message);

    [Fact]
    public void A_part_runs_in_one_place() =>
        Assert.Contains("both", Assert.Throws<InvalidOperationException>(() => Of(("Modules", "foyer,alpha"), ("Remote:alpha", "http://x"))).Message);

    [Fact]
    public void Only_the_front_passes_requests_on() => Assert.Throws<InvalidOperationException>(() => Of(("Modules", "alpha"), ("Remote:beta", "http://x")));
}
