using Foyer;
using Prospera.Server.Auth;
using Prospera.Server.Mcp;

namespace Prospera.UnitTests;

public class AssistantTurnsTests
{
    /// <summary>One account in two homes: its assistant's forecast in one doesn't hold up the other's.</summary>
    [Fact]
    public void One_forecast_at_a_time_for_each_person_in_each_home()
    {
        var turns = new AssistantTurns();
        var alex = new SignIn("https://issuer.example", "alex", "Alex");
        IDisposable? Take(Guid home)
        {
            using var _ = CurrentHome.Be(home);
            return turns.Take("get_forecast", alex);
        }

        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var first = Take(a);
        Assert.NotNull(first);
        Assert.Null(Take(a));
        Assert.NotNull(Take(b));
        // Let go of from anywhere.
        first.Dispose();
        Assert.NotNull(Take(a));
        Assert.Null(Take(b));
    }
}
