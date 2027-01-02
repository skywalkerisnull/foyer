using Npgsql;

namespace Foyer.Host.Parts;

/// <summary>
/// What the database last said, used again for a moment, and asked for by one at a time. An answer is as old as when it was asked for, however long it took: it may be from before a change made while it was
/// on its way. So whoever asks <paramref name="keep"/> after a change, or at once after <see cref="Forget"/>, never has one from before it, while the database answers.
/// </summary>
/// <param name="keep">How long an answer is used again.</param>
/// <param name="makeDo">How long the last one does while the database doesn't answer.</param>
/// <param name="place">Where it's kept. It may be gone from there at any time, and is then asked for again.</param>
internal sealed class KeptAnswer<T>(TimeProvider clock, Func<TimeSpan> keep, Func<TimeSpan> makeDo, Func<CancellationToken, Task<T>> read, IPlace<Answer<T>> place) where T : class
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim turn = new(1, 1);
    private readonly Lock change = new();
    private long? failed;
    private long forgotten;

    /// <summary>What was kept is out of date, and so is what's on its way: something was just changed here.</summary>
    public void Forget()
    {
        lock (change) (forgotten, place.Kept) = (forgotten + 1, null);
    }

    /// <param name="ct">Stops it.</param>
    /// <param name="within">For whoever needs one that's no older than this.</param>
    public async Task<T> GetAsync(CancellationToken ct, TimeSpan? within = null)
    {
        TimeSpan Keep() => within ?? keep();
        var came = clock.GetTimestamp();
        if (place.Kept is { } k && clock.GetElapsedTime(k.Asked) < Keep()) return k.Value;
        await turn.WaitAsync(ct);
        try
        {
            // One asked for since they came does however slow it was, or a slow database would be asked by each of them in turn.
            if (place.Kept is { } again && (again.Asked >= came || clock.GetElapsedTime(again.Asked) < Keep())) return again.Value;
            // Those who waited for one that failed don't each wait for their own.
            if (failed is { } f && clock.GetElapsedTime(f) < Keep()) return Last(null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            try
            {
                long before;
                lock (change) before = forgotten;
                var asked = clock.GetTimestamp();
                var value = await read(limit.Token);
                lock (change) if (before == forgotten) place.Kept = new(asked, value);
                failed = null;
                return value;
            }
            catch (Exception ex) when (ex is NpgsqlException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                failed = clock.GetTimestamp();
                return Last(ex);
            }
        }
        finally
        {
            turn.Release();
        }
    }

    private T Last(Exception? why) => place.Kept is { } k && clock.GetElapsedTime(k.Asked) < makeDo() ? k.Value : throw new PartsUnknownException(why);
}

/// <summary>What was answered, and when it was asked for, by a clock that only goes forward. One thing, so nobody sees the time of one answer with the words of another.</summary>
internal sealed record Answer<T>(long Asked, T Value) where T : class;

/// <summary>Where one thing is kept.</summary>
internal interface IPlace<T> where T : class
{
    T? Kept { get; set; }
}
