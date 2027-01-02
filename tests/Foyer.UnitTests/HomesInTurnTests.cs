namespace Foyer.UnitTests;

/// <summary>Large work is so many at once in a container, and no home waits for all that another has asked for.</summary>
public class HomesInTurnTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IDisposable?> WaitAsync(HomesInTurn turns, Guid home, TimeSpan? longest = null, CancellationToken? ct = null)
    {
        using var _ = CurrentHome.Be(home);
        return await turns.WaitAsync(longest ?? TimeSpan.FromSeconds(20), ct ?? Ct);
    }

    /// <summary>In which order they're done, each asked for in this one while something else is going on.</summary>
    private static async Task<string> OrderAsync(HomesInTurn turns, params (Guid Home, string Name)[] asked)
    {
        var order = new List<string>();
        var first = await WaitAsync(turns, A);
        var all = asked.Select(async a =>
        {
            using var turn = await WaitAsync(turns, a.Home);
            lock (order) order.Add(a.Name);
        }).ToList();
        first!.Dispose();
        await Task.WhenAll(all);
        return string.Join(' ', order);
    }

    [Fact]
    public async Task A_home_that_asks_for_much_is_passed_by_one_that_asks_for_little()
    {
        Assert.Equal("b1 c1 a1 b2 a2 a3", await OrderAsync(new(), (A, "a1"), (A, "a2"), (A, "a3"), (B, "b1"), (B, "b2"), (C, "c1")));
        // In one home it's as they came.
        Assert.Equal("1 2 3 4", await OrderAsync(new(), (A, "1"), (A, "2"), (A, "3"), (A, "4")));
    }

    [Fact]
    public async Task No_more_at_once_than_there_is_room_for()
    {
        var (room, there, most) = (2, 0, 0);
        var turns = new HomesInTurn(() => room);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
        {
            using var turn = await WaitAsync(turns, i % 3 == 0 ? A : B);
            var now = Interlocked.Increment(ref there);
            lock (turns) most = Math.Max(most, now);
            await Task.Delay(2, Ct);
            Interlocked.Decrement(ref there);
        }, Ct)));
        Assert.Equal(2, most);
        // As many as the home has chosen whose turn it is; and one, whatever it says.
        room = 0;
        using var one = await WaitAsync(turns, A);
        Assert.Null(await WaitAsync(turns, B, TimeSpan.FromMilliseconds(30)));
    }

    [Fact]
    public async Task One_home_may_have_room_for_more_than_another()
    {
        var turns = new HomesInTurn(() => CurrentHome.Id == A ? 1 : 2);
        using var first = await WaitAsync(turns, B);
        var waits = WaitAsync(turns, A);
        using var second = await WaitAsync(turns, B, TimeSpan.FromSeconds(5));
        Assert.NotNull(second);
        Assert.False(waits.IsCompleted);
        first!.Dispose();
        second.Dispose();
        (await waits)!.Dispose();
    }

    [Fact]
    public async Task Whoever_gives_up_leaves_the_turn_to_the_next()
    {
        var turns = new HomesInTurn();
        var first = await WaitAsync(turns, A);
        using var soon = new CancellationTokenSource();
        var (gone, late, next) = (WaitAsync(turns, B, ct: soon.Token), WaitAsync(turns, B, TimeSpan.FromMilliseconds(20)), WaitAsync(turns, C));
        await soon.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
        Assert.Null(await late);
        first!.Dispose();
        first.Dispose(); // Twice is once.
        using var mine = await next;
        Assert.NotNull(mine);
        Assert.Null(await WaitAsync(turns, B, TimeSpan.FromMilliseconds(20)));
    }

    [Fact]
    public async Task Without_a_home_it_fails()
    {
        using var _ = CurrentHome.None();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new HomesInTurn().WaitAsync(Ct));
    }
}
