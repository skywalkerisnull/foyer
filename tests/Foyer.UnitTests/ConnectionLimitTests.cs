namespace Foyer.UnitTests;

public class ConnectionLimitTests
{
    [Fact]
    public void Connections_have_limits_unless_the_settings_give_their_own()
    {
        var ours = ModuleDatabase.Limited("Host=x;Database=foyer", 10);
        Assert.Equal((10, 15), (ours.MaxPoolSize, ours.CommandTimeout));
        var theirs = ModuleDatabase.Limited("Host=x;maximum pool size=3;Command Timeout=60", 10);
        Assert.Equal((3, 60), (theirs.MaxPoolSize, theirs.CommandTimeout));
    }
}
