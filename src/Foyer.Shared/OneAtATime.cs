namespace Foyer;

/// <summary>
/// One at a time in this container, for a piece of work of this home's. Two homes never wait for each other. Nothing is kept of a name that nobody has or waits for.
/// </summary>
public sealed class OneAtATime
{
    private readonly Dictionary<(Guid Home, string What), Line> lines = [];

    /// <summary>Until what it gives is disposed of.</summary>
    public async Task<IDisposable> WaitAsync(string what, CancellationToken ct)
    {
        var key = (CurrentHome.Id, what);
        Line line;
        lock (lines)
        {
            if (!lines.TryGetValue(key, out line!)) lines.Add(key, line = new());
            line.There++;
        }

        try
        {
            await line.Turn.WaitAsync(ct);
        }
        catch
        {
            Leave(key, line);
            throw;
        }

        return new Mine(() =>
        {
            line.Turn.Release();
            Leave(key, line);
        });
    }

    /// <summary>Whether somebody has it just now.</summary>
    public bool IsTaken(string what)
    {
        lock (lines) return lines.ContainsKey((CurrentHome.Id, what));
    }

    /// <summary>How many names somebody has or waits for.</summary>
    public int Count
    {
        get { lock (lines) return lines.Count; }
    }

    private void Leave((Guid, string) key, Line line)
    {
        lock (lines)
        {
            if (--line.There == 0) lines.Remove(key);
        }
    }

    private sealed class Line
    {
        public readonly SemaphoreSlim Turn = new(1, 1);
        public int There;
    }

    private sealed class Mine(Action over) : IDisposable
    {
        private Action? over = over;
        public void Dispose() => Interlocked.Exchange(ref over, null)?.Invoke();
    }
}
