namespace Foyer.UnitTests;

/// <summary>What's remembered is each home's own, and all of it together stays within one limit.</summary>
public class HomeMemoryTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private readonly Clock clock = new();
    private long most = 1 << 20;
    private readonly HomeMemory memory;

    public HomeMemoryTests() => memory = new(clock, () => most, () => TimeSpan.FromMinutes(15));

    private sealed class Clock : TimeProvider
    {
        private long now = TimeSpan.TicksPerDay;
        public void On(TimeSpan by) => now += by.Ticks;
        public override long GetTimestamp() => now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class Words
    {
        public string? Said { get; set; }
    }

    private Words Of(Guid home, string what = "a.words")
    {
        using var _ = CurrentHome.Be(home);
        return memory.Of(what, () => new Words());
    }

    private void Weighs(Guid home, long bytes, Words? which = null)
    {
        using var _ = CurrentHome.Be(home);
        memory.Weighs("a.words", which ?? memory.Of("a.words", () => new Words()), bytes);
    }

    [Fact]
    public void Each_home_has_its_own()
    {
        Of(A).Said = "A's";
        Assert.Null(Of(B).Said);
        Of(B).Said = "B's";
        Assert.Equal("A's", Of(A).Said);
        Assert.Null(Of(A, "b.words").Said);
    }

    [Fact]
    public void Nothing_is_remembered_for_no_home()
    {
        using var _ = CurrentHome.None();
        Assert.Throws<InvalidOperationException>(() => memory.Of("a.words", () => new Words()));
        Assert.Equal((0, 0), memory.Holds);
    }

    [Fact]
    public void Five_hundred_homes_stay_within_the_limit()
    {
        for (var i = 0; i < 500; i++)
        {
            Weighs(Guid.NewGuid(), 10_000);
            clock.On(TimeSpan.FromMilliseconds(1));
            Assert.True(memory.Holds.Bytes <= most);
        }

        Assert.Equal(104, memory.Holds.Homes);
    }

    [Fact]
    public async Task And_so_when_they_come_at_once()
    {
        await Parallel.ForAsync(0, 500, TestContext.Current.CancellationToken, (i, _) =>
        {
            var home = Guid.NewGuid();
            Of(home).Said = home.ToString();
            Weighs(home, 10_000);
            // Or forgotten meanwhile, and begun anew.
            var said = Of(home).Said;
            Assert.True(said is null || said == home.ToString());
            return ValueTask.CompletedTask;
        });
        Of(A);
        Weighs(A, 2000);
        Assert.InRange(memory.Holds.Bytes, 1, most);
    }

    [Fact]
    public void The_one_longest_unused_goes_first()
    {
        Weighs(A, 400_000);
        clock.On(TimeSpan.FromSeconds(1));
        Weighs(B, 400_000);
        clock.On(TimeSpan.FromSeconds(1));
        var a = Of(A);
        clock.On(TimeSpan.FromSeconds(1));
        var b = Of(B, "b.words");
        Weighs(Guid.NewGuid(), 400_000);
        Assert.NotSame(a, Of(A));
        Assert.Same(b, Of(B, "b.words"));
    }

    [Fact]
    public void The_one_that_asks_is_never_forgotten()
    {
        // As it is where there's one home: neither the limit nor time takes anything from it.
        var (a, other) = (Of(A), Of(A, "b.words"));
        Weighs(A, most * 3);
        Assert.Same(a, Of(A));
        clock.On(TimeSpan.FromDays(3));
        Assert.Same(a, Of(A));
        Assert.Same(other, Of(A, "b.words"));
        Of(B);
        Assert.NotSame(a, Of(A));
    }

    [Fact]
    public void One_left_alone_is_forgotten()
    {
        var a = Of(A);
        clock.On(TimeSpan.FromMinutes(14));
        Of(B);
        Assert.Same(a, Of(A));
        clock.On(TimeSpan.FromMinutes(15));
        Of(B);
        Assert.Equal(1, memory.Holds.Homes);
        Assert.NotSame(a, Of(A));
    }

    [Fact]
    public void What_was_forgotten_meanwhile_counts_for_nothing()
    {
        var a = Of(A);
        clock.On(TimeSpan.FromMinutes(20));
        Of(B);
        Weighs(A, 5000);
        Assert.Equal((2, 5000 + HomeMemory.Little), memory.Holds);
        Weighs(A, 90_000, a);
        Assert.Equal((2, 5000 + HomeMemory.Little), memory.Holds);
        Weighs(A, 3000);
        Assert.Equal((2, 3000 + HomeMemory.Little), memory.Holds);
    }

    [Fact]
    public void A_smaller_limit_holds_from_the_next_thing()
    {
        Weighs(A, 500_000);
        Weighs(B, 400_000);
        most = 450_000;
        clock.On(TimeSpan.FromMinutes(1));
        Of(B);
        Assert.Equal((1, 400_000), memory.Holds);
    }
}
