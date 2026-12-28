namespace Prospera.Server.Web;

/// <summary>Lets as many exports run at a time as <see cref="ProsperaSettings.ExportsAtOnce"/> says, one unless it's changed: a few large ones at once would take more memory than the server has.</summary>
internal sealed class ExportTurn(ISettings settings)
{
    private readonly Lock gate = new();
    private readonly LinkedList<TaskCompletionSource> waiting = [];
    private int running;

    /// <returns>The turn, to dispose of when the file is made; null when it didn't come in time.</returns>
    public async Task<IDisposable?> TakeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            waiting.AddLast(mine);
            Next();
        }

        try
        {
            // A large export takes a few seconds.
            await mine.Task.WaitAsync(settings.Get(ProsperaSettings.ExportsWait), ct);
            return new Taken(this);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            lock (gate)
            {
                // Its turn may have come at that same moment: then it goes to the next.
                if (!waiting.Remove(mine)) running--;
                Next();
            }

            if (ex is TimeoutException) return null;
            throw;
        }
    }

    // Asked each time, so a change is in use at the next turn. Those that run go on.
    private void Next()
    {
        while (waiting.First is { } first && running < settings.Get(ProsperaSettings.ExportsAtOnce))
        {
            waiting.RemoveFirst();
            running++;
            first.Value.SetResult();
        }
    }

    private void Done()
    {
        lock (gate)
        {
            running--;
            Next();
        }
    }

    private sealed class Taken(ExportTurn turns) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0) turns.Done();
        }
    }
}
