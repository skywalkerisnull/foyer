namespace Prospera.Server.Infrastructure;

/// <summary>
/// Work for the processors alone, spread over a few of them. Everything that uses it takes turns, so that there is never more begun in the whole server than
/// <see cref="ProsperaSettings.ForecastsAtOnce"/>, nor than there are processors. Such work must not wait for any other work of this kind.
/// </summary>
public sealed class SideBySide(HomeChoices home)
{
    private readonly Lock gate = new();
    private readonly Queue<TaskCompletionSource> waiting = [];
    private int running;

    internal async Task<T> RunAsync<T>(Func<T> work)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            waiting.Enqueue(turn);
            Begin();
        }

        await turn.Task.ConfigureAwait(false);
        try
        {
            return await Task.Run(work).ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
            {
                running--;
                Begin();
            }
        }
    }

    /// <summary>Gives turns to those who have waited longest, for as many as may run. That is asked each time, so a change is in use from the next piece of work on.</summary>
    private void Begin()
    {
        var most = Math.Clamp(home.Get(ProsperaSettings.ForecastsAtOnce), 1, Environment.ProcessorCount);
        for (; running < most && waiting.TryDequeue(out var next); running++) next.SetResult();
    }
}
