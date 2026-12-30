namespace Prospera.Server.Infrastructure;

/// <summary>
/// Goes with a loop that can be long. Each time it looks at something it says so here, which stops it once nobody waits for it any more, and counts how often it looked.
/// </summary>
public sealed class LongWork(CancellationToken ct = default)
{
    /// <summary>How many times something was looked at so far.</summary>
    public long Steps { get; private set; }

    public void Step()
    {
        Steps++;
        ct.ThrowIfCancellationRequested();
    }
}
