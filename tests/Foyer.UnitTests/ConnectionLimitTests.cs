namespace Foyer.UnitTests;

public class ConnectionLimitTests
{
    [Fact]
    public void Connections_have_limits_unless_the_settings_give_their_own()
    {
        var ours = ModuleDatabase.Limited("Host=x;Database=foyer", 10);
        Assert.Equal((10, 15, 60), (ours.MaxPoolSize, ours.CommandTimeout, ours.ConnectionIdleLifetime));
        var theirs = ModuleDatabase.Limited("Host=x;maximum pool size=3;Command Timeout=60;connection idle lifetime=200", 10);
        Assert.Equal((3, 60, 200), (theirs.MaxPoolSize, theirs.CommandTimeout, theirs.ConnectionIdleLifetime));
    }
}
