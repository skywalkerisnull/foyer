namespace Prospera.Server.Web;

/// <summary>Lets one export run at a time: a few large ones at once would take more memory than the server has.</summary>
internal sealed class ExportTurn : IDisposable
{
    private readonly SemaphoreSlim turn = new(1, 1);

    /// <summary>How long one waits for those before it. A large export takes a few seconds.</summary>
    public TimeSpan Longest { get; set; } = TimeSpan.FromSeconds(30);

    /// <returns>The turn, to dispose of when the file is made; null when it didn't come in time.</returns>
    public async Task<IDisposable?> TakeAsync(CancellationToken ct) => await turn.WaitAsync(Longest, ct) ? new Taken(turn) : null;

    public void Dispose() => turn.Dispose();

    private sealed class Taken(SemaphoreSlim turn) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0) turn.Release();
        }
    }
}
