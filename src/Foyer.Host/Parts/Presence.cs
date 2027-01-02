using Foyer.Host.Home;

namespace Foyer.Host.Parts;

/// <summary>
/// Whether anybody is using this container. With nobody there it seldom asks what's been changed elsewhere, and the first to come back has it asked for them before they're answered: nobody is ever shown a page by
/// settings or rights that are older than they'd be with people there. An open live connection is somebody there; a health check isn't.
/// </summary>
public sealed class Presence(ISettings settings, TimeProvider clock)
{
    /// <summary>After the last of them has been answered.</summary>
    internal static readonly TimeSpan After = TimeSpan.FromMinutes(1);
    /// <summary>A database that doesn't answer keeps nobody waiting longer than this: what was last known holds, as it does with people there.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly Lock turn = new();
    private int here;
    private long last = clock.GetTimestamp();
    private Task woken = Task.CompletedTask;

    public bool IsAway
    {
        get
        {
            lock (turn) return here == 0 && clock.GetElapsedTime(last) >= After;
        }
    }

    /// <summary>How long what's known may be used again: as said, and with nobody there as long as that's set to.</summary>
    public TimeSpan Keep(TimeSpan usual) => IsAway ? PartSettings.Longer(usual, settings.Get(ServerSettings.UnusedLook)) : usual;

    /// <summary>Somebody's there until what they asked for is done.</summary>
    /// <param name="wake">Asks what's been changed meanwhile. Whoever comes while it's asked waits for the same answer.</param>
    /// <param name="next">What they asked for.</param>
    public async Task WhileAsync(Func<CancellationToken, Task> wake, Func<Task> next)
    {
        Task ready;
        lock (turn)
        {
            if (here == 0 && clock.GetElapsedTime(last) >= After) woken = WakeAsync(wake);
            here++;
            ready = woken;
        }

        try
        {
            await ready;
            await next();
        }
        finally
        {
            lock (turn) (here, last) = (here - 1, clock.GetTimestamp());
        }
    }

    private static async Task WakeAsync(Func<CancellationToken, Task> wake)
    {
        // Never under the lock.
        await Task.Yield();
        using var limit = new CancellationTokenSource(Limit);
        try
        {
            await wake(limit.Token);
        }
        catch (Exception)
        {
            // What was last known holds. Whoever looks for changes looks again in a moment now, and says so in the log.
        }
    }
}
