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

    [Fact]
    public void A_home_never_stays_on_a_connection_whatever_was_asked_for()
    {
        var c = ModuleDatabase.Limited("Host=x;No Reset On Close=true;Include Error Detail=true;Options=-c work_mem=8MB;Application Name=ours", 20);
        Assert.Equal((false, false), (c.NoResetOnClose, c.IncludeErrorDetail));
        // One connection lent to several at once. Npgsql had it once and knows it no more: if it comes back, it has to be off here.
        Assert.ThrowsAny<ArgumentException>(() => ModuleDatabase.Limited("Host=x;Multiplexing=true", 20));
        Assert.Equal(("-c work_mem=8MB -c jit=off", "ours"), (c.Options, c.ApplicationName));
        Assert.Equal(("-c jit=off", "foyer"), (ModuleDatabase.Limited("Host=x", 20).Options, ModuleDatabase.Limited("Host=x", 20).ApplicationName));
    }
}
