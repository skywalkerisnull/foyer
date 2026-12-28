namespace Foyer.Host.Weather;

/// <summary>
/// Fetches the weather every four hours, once an adult has said where home is. Every container runs this and one of them fetches each time (<see cref="WeatherStore.ClaimAsync"/>). When it can't, the last
/// good weather stays, with its age.
/// </summary>
internal sealed class WeatherWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<WeatherWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        // Often, so whoever has just said where home is sees its weather; a look that finds nothing due costs a row.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    await RoundAsync(stopping);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Couldn't keep the weather; trying again later.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    internal async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (store, source) = (scope.ServiceProvider.GetRequiredService<WeatherStore>(), scope.ServiceProvider.GetRequiredService<OpenMeteo>());
        if (await store.ClaimAsync(ct) is not { } place) return;
        await Telemetry.RoundAsync("home", "fetch weather", async () =>
        {
            try
            {
                // Nobody is asked about a place that isn't home any more.
                if (!await store.KeepAsync(place, await source.ForecastAsync(place, clock.GetUtcNow(), ct), ct)) return;
            }
            catch (NoWeatherException ex)
            {
                log.LogWarning(ex, "No weather: {Why}", ex.Message);
                // Told to ask less often, it waits for the next ordinary time.
                if (!ex.TooMany) await store.FailedAsync(place, ct);
                return;
            }

            if (store.YearsWanted(place) is not { } years) return;
            try
            {
                var past = await source.PastAsync(place, years.From, years.To, ct);
                await store.KeepUsualAsync(place, ClimateRules.Usual(past, south: place.LatitudeTenths < 0), years, ct);
            }
            catch (NoWeatherException ex)
            {
                // With the next forecast.
                log.LogWarning(ex, "No past weather: {Why}", ex.Message);
            }
        });
    }
}
