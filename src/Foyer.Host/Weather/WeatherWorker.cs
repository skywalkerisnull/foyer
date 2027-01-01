using Foyer.Host.Data;
using Foyer.Host.Moving;

namespace Foyer.Host.Weather;

/// <summary>
/// Fetches the weather every four hours, or every hour from Home Assistant, once an adult has said where home is and where it comes from. Every container runs this and one of them fetches each time (<see cref="WeatherStore.ClaimAsync"/>). When it can't, the last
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
        var (store, openMeteo, house) = (scope.ServiceProvider.GetRequiredService<WeatherStore>(), scope.ServiceProvider.GetRequiredService<OpenMeteo>(), scope.ServiceProvider.GetRequiredService<HouseWeather>());
        await LookAheadAsync(store, scope.ServiceProvider.GetRequiredService<HomeMover>(), openMeteo, ct);
        if (await store.ClaimAsync(ct) is not { } place) return;
        var fromHouse = place.Source == WeatherPlaceEntity.HomeAssistant;
        await Telemetry.RoundAsync("home", "fetch weather", async () =>
        {
            try
            {
                // Nobody is asked about a place that isn't home any more.
                var fetched = fromHouse ? await house.FetchAsync(place, clock.GetUtcNow(), ct) : new Fetched(await openMeteo.ForecastAsync(place, clock.GetUtcNow(), ct), []);
                if (!await store.KeepAsync(place, fetched, ct)) return;
            }
            catch (NoWeatherException ex)
            {
                log.LogWarning(ex, "No weather: {Why}", ex.Message);
                // Told to ask less often, it waits for the next ordinary time.
                await store.FailedAsync(place, fromHouse ? ex.Message : "Open-Meteo isn't answering.", soon: !ex.TooMany, ct);
                return;
            }

            if (!place.AsksOpenMeteo || store.YearsWanted(place) is not { } years) return;
            try
            {
                var past = await openMeteo.PastAsync(place, years.From, years.To, ct);
                await store.KeepUsualAsync(place, ClimateRules.Usual(past, south: place.LatitudeTenths < 0), years, ct);
            }
            catch (NoWeatherException ex)
            {
                // With the next forecast.
                log.LogWarning(ex, "No past weather: {Why}", ex.Message);
            }
        });
    }

    /// <summary>What it's usually like where they're moving to, so they can see what changes before the day (ADR-0027).</summary>
    private async Task LookAheadAsync(WeatherStore store, HomeMover mover, OpenMeteo openMeteo, CancellationToken ct)
    {
        if (await mover.ClaimLookAsync(ct) is not { } home) return;
        var years = store.YearsWanted(home) ?? throw new InvalidOperationException("It was asked about already.");
        try
        {
            await mover.KeepLookAsync(home, ClimateRules.Usual(await openMeteo.PastAsync(home, years.From, years.To, ct), south: home.LatitudeTenths < 0), years, ct);
        }
        catch (NoWeatherException ex)
        {
            log.LogWarning(ex, "No past weather of where they're moving to: {Why}", ex.Message);
        }
    }
}
