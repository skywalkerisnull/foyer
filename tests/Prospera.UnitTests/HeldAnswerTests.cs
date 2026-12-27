using Prospera.Server.Infrastructure;

namespace Prospera.UnitTests;

public class HeldAnswerTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Everyone_gets_one_answer_until_it_is_old()
    {
        var clock = new SetClock();
        var asked = 0;
        var release = new TaskCompletionSource();
        var held = new HeldAnswer<int>(async () =>
        {
            var number = Interlocked.Increment(ref asked);
            await release.Task;
            return number;
        }, TimeSpan.FromSeconds(5), clock);
        using var impatient = new CancellationTokenSource();

        var givesUp = held.GetAsync(impatient.Token);
        var crowd = Enumerable.Range(0, 100).Select(_ => held.GetAsync(Ct)).ToList();
        await impatient.CancelAsync();
        // Still being asked: no second question, however long it takes.
        clock.Now = TimeSpan.FromSeconds(30);
        var late = held.GetAsync(Ct);
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => givesUp);
        Assert.All(await Task.WhenAll([.. crowd, late]), answer => Assert.Equal(1, answer));
        Assert.Equal(2, await held.GetAsync(Ct));
        clock.Now += TimeSpan.FromSeconds(4);
        Assert.Equal(2, await held.GetAsync(Ct));
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(3, await held.GetAsync(Ct));
    }

    private sealed class SetClock : TimeProvider
    {
        public TimeSpan Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }
}
