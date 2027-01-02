namespace Foyer.UnitTests;

public class OneAtATimeTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly OneAtATime turns = new();

    private async Task<IDisposable> WaitAsync(Guid home, string what = "w", CancellationToken? ct = null)
    {
        using var _ = CurrentHome.Be(home);
        return await turns.WaitAsync(what, ct ?? Ct);
    }

    [Fact]
    public async Task Each_waits_for_its_own_homes_and_for_nobody_elses()
    {
        using var first = await WaitAsync(A);
        using var theirs = await WaitAsync(B).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        using var another = await WaitAsync(A, "other").WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var second = WaitAsync(A);
        Assert.False(second.IsCompleted);
        first.Dispose();
        first.Dispose(); // Twice is once.
        using var mine = await second.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var third = WaitAsync(A);
        Assert.False(third.IsCompleted);
        mine.Dispose();
        (await third).Dispose();
    }

    [Fact]
    public async Task Nothing_is_kept_of_a_name_nobody_has()
    {
        var held = await WaitAsync(A);
        using var soon = new CancellationTokenSource();
        var gone = WaitAsync(A, ct: soon.Token);
        await soon.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
        Assert.Equal(1, turns.Count);
        held.Dispose();
        Assert.Equal(0, turns.Count);
        (await WaitAsync(A)).Dispose();
        Assert.Equal(0, turns.Count);
    }

    [Fact]
    public async Task Without_a_home_it_fails()
    {
        using var _ = CurrentHome.None();
        await Assert.ThrowsAsync<InvalidOperationException>(() => turns.WaitAsync("w", Ct));
    }
}
