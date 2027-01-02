namespace Foyer;

/// <summary>
/// Large work: no more at once in this container than there's room for, and homes in turn (ADR-0028, section 7). Of those waiting, the home goes next whose last turn began longest ago, so one that asks for a hundred
/// things holds up another for no longer than what's being done now. Within a home it's whoever has waited longest.
/// </summary>
/// <param name="most">How many at once. Asked each time, as the home whose turn it would be, so a change is in use from the next turn on. Less than one counts as one.</param>
public sealed class HomesInTurn(Func<int> most)
{
    private readonly Lock gate = new();
    /// <summary>The homes that somebody waits in, the one next first.</summary>
    private readonly LinkedList<Line> lines = [];
    private readonly Dictionary<Guid, long> had = [];
    private int running;
    private long turns;

    /// <summary>One at a time.</summary>
    public HomesInTurn() : this(() => 1)
    {
    }

    /// <summary>A turn, to dispose of when the work is done.</summary>
    public async Task<IDisposable> WaitAsync(CancellationToken ct) => await WaitAsync(Timeout.InfiniteTimeSpan, ct) ?? throw new InvalidOperationException("A wait without an end has ended.");

    /// <returns>The turn, or null when it didn't come in time.</returns>
    public async Task<IDisposable?> WaitAsync(TimeSpan longest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (home, mine) = (CurrentHome.Id, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (gate)
        {
            if (lines.FirstOrDefault(l => l.Home == home) is not { } line) Join(line = new(home, had.GetValueOrDefault(home)));
            line.Waiting.AddLast(mine);
            Next();
        }

        try
        {
            await mine.Task.WaitAsync(longest, ct).ConfigureAwait(false);
            return new Taken(this);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            lock (gate)
            {
                // Its turn may have come at that same moment: then it goes to the next.
                if (lines.FirstOrDefault(l => l.Home == home) is { } line && line.Waiting.Remove(mine))
                {
                    if (line.Waiting.Count == 0) lines.Remove(line);
                }
                else
                {
                    running--;
                }

                Next();
            }

            if (ex is TimeoutException) return null;
            throw;
        }
    }

    /// <summary>After those whose last turn was longer ago.</summary>
    private void Join(Line line)
    {
        var after = lines.Last;
        while (after is not null && after.Value.Had > line.Had) after = after.Previous;
        if (after is null) lines.AddFirst(line);
        else lines.AddAfter(after, line);
    }

    private void Next()
    {
        for (var at = lines.First; at is not null;)
        {
            // Another home may have room for more at once than this one.
            if (running >= Most(at.Value.Home))
            {
                at = at.Next;
                continue;
            }

            var line = at.Value;
            lines.Remove(at);
            var next = line.Waiting.First!.Value;
            line.Waiting.RemoveFirst();
            (line.Had, running) = (++turns, running + 1);
            // Only the homes that had a turn while others waited have to be told apart.
            if (lines.Count == 0 && line.Waiting.Count == 0) had.Clear();
            had[line.Home] = line.Had;
            if (line.Waiting.Count > 0) Join(line);
            next.SetResult();
            at = lines.First;
        }
    }

    private int Most(Guid home)
    {
        using var _ = CurrentHome.Be(home);
        return Math.Max(most(), 1);
    }

    private void Done()
    {
        lock (gate)
        {
            running--;
            Next();
        }
    }

    private sealed class Line(Guid home, long had)
    {
        public Guid Home { get; } = home;
        public long Had { get; set; } = had;
        public LinkedList<TaskCompletionSource> Waiting { get; } = [];
    }

    private sealed class Taken(HomesInTurn turns) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0) turns.Done();
        }
    }
}
