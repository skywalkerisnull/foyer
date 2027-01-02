using Foyer;
using Mise.Server.Notifications;
using Mise.Server.Plans;

namespace Mise.UnitTests;

/// <summary>What Mise remembers and passes on is one home's.</summary>
public class WeekRuleMemoryTests
{
    [Fact]
    public void Each_home_has_its_own_first_day_and_reads_it_once()
    {
        var (a, b, reads) = (Guid.NewGuid(), Guid.NewGuid(), 0);
        var rule = new WeekRule(Asking.Memory(), () =>
        {
            reads++;
            return new(CurrentHome.Id == a ? DayOfWeek.Monday : DayOfWeek.Sunday, 3);
        });
        DayOfWeek In(Guid home)
        {
            using var _ = CurrentHome.Be(home);
            return rule.Starts;
        }

        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Sunday], [In(a), In(b), In(a), In(b)]);
        Assert.Equal(2, reads);
    }

    /// <summary>A forgotten one is read again. It's never the usual day for want of knowing.</summary>
    [Fact]
    public void One_that_was_forgotten_is_read_again()
    {
        // Room for one home.
        var rule = new WeekRule(new HomeMemory(TimeProvider.System, () => HomeMemory.Little, () => TimeSpan.FromMinutes(15)), () => new(DayOfWeek.Wednesday, 1));
        foreach (var home in Enumerable.Repeat(new[] { Guid.NewGuid(), Guid.NewGuid() }, 2).SelectMany(h => h))
        {
            using var _ = CurrentHome.Be(home);
            Assert.Equal(DayOfWeek.Wednesday, rule.Starts);
        }
    }

    [Fact]
    public async Task News_of_the_plan_says_which_home_it_is_of()
    {
        var queue = new NotificationQueue();
        var homes = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var home in homes)
        {
            using var _ = CurrentHome.Be(home);
            queue.Post(new(PlanActivityKind.Voted, Guid.NewGuid(), "alex", "Alex", DateTimeOffset.UnixEpoch));
        }

        foreach (var home in homes) Assert.Equal(home, (await queue.Reader.ReadAsync(TestContext.Current.CancellationToken)).Home);
    }
}
