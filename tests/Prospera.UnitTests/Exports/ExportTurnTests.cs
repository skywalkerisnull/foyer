using Prospera.Server.Web;

namespace Prospera.UnitTests.Exports;

/// <summary>One export at a time, and nobody keeps a turn they don't use.</summary>
public class ExportTurnTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_next_waits_for_the_one_before_it()
    {
        using var turns = new ExportTurn();
        var first = await turns.TakeAsync(Ct);
        var second = turns.TakeAsync(Ct);

        Assert.False(second.IsCompleted);
        first!.Dispose();
        using var taken = await second;
        Assert.NotNull(taken);
    }

    [Fact]
    public async Task One_that_waits_too_long_gets_none_and_holds_up_nobody()
    {
        using var turns = new ExportTurn { Longest = TimeSpan.FromMilliseconds(20) };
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
        using var turns = new ExportTurn();
        using var gone = new CancellationTokenSource();
        var first = await turns.TakeAsync(Ct);
        var waiting = turns.TakeAsync(gone.Token);

        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        first!.Dispose();
        using var next = await turns.TakeAsync(Ct);
        Assert.NotNull(next);
    }
}
