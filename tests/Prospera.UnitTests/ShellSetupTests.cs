using Prospera.Server.Web.Shell;

namespace Prospera.UnitTests;

public class ShellSetupTests
{
    [Fact]
    public void Accounts_and_a_week_are_asked_for_and_a_bank_is_if_they_like()
    {
        Assert.Equal([("prospera.accounts", false, false), ("prospera.payments", false, true), ("prospera.week", false, false)], ShellSetup.Steps(0, 0, 0).Select(s => (s.Id, s.Done, s.IfYouLike)));
        Assert.All(ShellSetup.Steps(4, 1, 6), s => Assert.True(s.Done));
    }
}
