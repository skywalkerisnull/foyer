using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Feeding.Services.Ambient;

/// <summary>
/// Periodically polls the Ecowitt gateway and appends a reading per channel, so
/// there's an ambient time series to chart + for Lumen to correlate with sleep.
/// Resilient: a poll failure (device unreachable) is logged and retried next tick.
/// Disabled (no-op) unless <c>Ecowitt:Enabled</c> is set.
/// </summary>
public sealed class EcowittCaptureService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly EcowittOptions _options;
    private readonly ILogger<EcowittCaptureService> _logger;

    public EcowittCaptureService(IServiceProvider sp, IOptions<EcowittOptions> options, ILogger<EcowittCaptureService> logger)
    {
        _sp = sp;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Ecowitt capture disabled (Ecowitt:Enabled=false).");
            return;
        }
        _logger.LogInformation("Ecowitt capture every {Min} min from {Url}.", _options.PollMinutes, _options.BaseUrl);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _options.PollMinutes)));
        try
        {
            do
            {
                await CaptureAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task CaptureAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var client = scope.ServiceProvider.GetRequiredService<IEcowittClient>();
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<FeedingContext>>();

            var readings = await client.GetReadingsAsync(ct);
            if (readings.Count == 0) return;

            using var db = factory.CreateDbContext();
            var now = DateTime.UtcNow;
            foreach (var r in readings)
                db.EnvironmentReadings.Add(new EnvironmentReading
                {
                    RecordedAt = now, Source = "ecowitt", Channel = r.Channel,
                    SensorName = r.Name, TemperatureCelsius = r.TemperatureCelsius, HumidityPercent = r.HumidityPercent,
                });
            await db.SaveChangesAsync(ct);

            // Targeted push: only the nursery-temperature surfaces refresh — not
            // every dashboard card + timeline on every circuit (which a global
            // NotifyDataChanged every ~5 min would cause).
            await scope.ServiceProvider.GetRequiredService<IRealTimeService>().NotifyEnvironmentChangedAsync();
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ecowitt capture failed (device unreachable?) — will retry next tick.");
        }
    }
}
