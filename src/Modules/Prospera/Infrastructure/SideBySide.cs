namespace Prospera.Server.Infrastructure;

/// <summary>
/// Work for the processors alone, spread over a few of them. Everything that uses it takes turns, and so do homes, so that there is never more begun in the whole server than
/// <see cref="ProsperaSettings.ForecastsAtOnce"/>, nor than there are processors. Such work must not wait for any other work of this kind.
/// </summary>
public sealed class SideBySide(HomeChoices home)
{
    private readonly HomesInTurn turns = new(() => Math.Min(home.Get(ProsperaSettings.ForecastsAtOnce), Environment.ProcessorCount));

    internal async Task<T> RunAsync<T>(Func<T> work)
    {
        using var turn = await turns.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        return await Task.Run(work).ConfigureAwait(false);
    }
}
