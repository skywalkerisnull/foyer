using Microsoft.Extensions.Options;
using Prospera.Server.Forecasts;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// Work for the processors alone, spread over a few of them. Everything that uses it takes turns, so that there is never more at once
/// in the whole server than <see cref="ForecastSettings.AtOnce"/>. Such work must not wait for any other work of this kind.
/// </summary>
public sealed class SideBySide(IOptions<ForecastSettings> settings)
{
    private readonly SemaphoreSlim turns = new(Math.Clamp(settings.Value.AtOnce, 1, Environment.ProcessorCount));

    internal async Task<T> RunAsync<T>(Func<T> work)
    {
        await turns.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(work).ConfigureAwait(false);
        }
        finally
        {
            turns.Release();
        }
    }
}
