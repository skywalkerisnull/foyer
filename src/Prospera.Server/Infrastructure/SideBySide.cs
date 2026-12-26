namespace Prospera.Server.Infrastructure;

/// <summary>
/// Work for the processors alone, spread over them. Everything that uses it takes turns, so that there is never more at once in
/// the whole server than there are processors. Such work must not wait for any other work of this kind.
/// </summary>
internal static class SideBySide
{
    private static readonly SemaphoreSlim Turns = new(Environment.ProcessorCount);

    public static async Task<T> RunAsync<T>(Func<T> work)
    {
        await Turns.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(work).ConfigureAwait(false);
        }
        finally
        {
            Turns.Release();
        }
    }
}
