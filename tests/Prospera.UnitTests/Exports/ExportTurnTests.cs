using Prospera.Server;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Exports;

/// <summary>One export at a time unless more are allowed, and nobody keeps a turn they don't use.</summary>
public class ExportTurnTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_next_waits_for_the_one_before_it()
    {
        var turns = new ExportTurn(new Chosen());
        var first = await turns.TakeAsync(Ct);
        var second = turns.TakeAsync(Ct);

        Assert.False(second.IsCompleted);
        first!.Dispose();
        using var taken = await second;
        Assert.NotNull(taken);
    }

    [Fact, Setting("prospera.exports_wait")]
    public async Task One_that_waits_too_long_gets_none_and_holds_up_nobody()
    {
        var turns = new ExportTurn(new Chosen().With(ProsperaSettings.ExportsWait, TimeSpan.FromMilliseconds(20)));
        var first = await turns.TakeAsync(Ct);

        Assert.Null(await turns.TakeAsync(Ct));
        first!.Dispose();
        // Giving it back twice doesn't let two in.
        first.Dispose();
        using var next = await turns.TakeAsync(Ct);
        Assert.NotNull(next);
        Assert.Null(await turns.TakeAsync(Ct));
    }

    [Fact]
    public async Task One_that_is_cancelled_while_it_waits_leaves_the_turn_to_others()
    {
        var turns = new ExportTurn(new Chosen());
        using var gone = new CancellationTokenSource();
        var first = await turns.TakeAsync(Ct);
        var waiting = turns.TakeAsync(gone.Token);

        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        first!.Dispose();
        using var next = await turns.TakeAsync(Ct);
        Assert.NotNull(next);
    }

    [Fact, Setting("prospera.exports_at_once")]
    public async Task As_many_go_at_once_as_are_allowed_when_a_turn_comes()
    {
        var chosen = new Chosen().With(ProsperaSettings.ExportsAtOnce, 2);
        var turns = new ExportTurn(chosen);
        var (first, second, third) = (await turns.TakeAsync(Ct), await turns.TakeAsync(Ct), turns.TakeAsync(Ct));
        Assert.False(third.IsCompleted);

        // Fewer from now on: the two that run go on, and the next waits for both.
        chosen.With(ProsperaSettings.ExportsAtOnce, 1);
        first!.Dispose();
        Assert.False(third.IsCompleted);
        second!.Dispose();
        using var taken = await third;
        Assert.NotNull(taken);
    }
}
