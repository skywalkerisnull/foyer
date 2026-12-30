namespace Foyer;

/// <summary>Work that goes on for as long as Foyer runs.</summary>
public static class BackgroundWork
{
    /// <summary>
    /// The work, ended quietly when it's Foyer that is stopping: that isn't a failure, and one was logged for it whenever the host was put away without being stopped first.
    /// Anything else that ends it is a failure still, and so is something else having been cancelled.
    /// </summary>
    public static async Task UntilStoppedAsync(Task work, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            await work;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Stopping.
        }
    }
}
