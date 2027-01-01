using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Services;
using Feeding.Services.Ambient;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Feeding.Module.Api;

/// <summary>Takes the house's room temperatures from its sensors' gateway, every few minutes. With several servers one takes each round.</summary>
internal sealed class RoomReadings(IParts parts, IFeatures features, IServiceScopeFactory scopes, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, IOptionsMonitor<EcowittOptions> options, Ways ways, TimeProvider clock, ILogger<RoomReadings> log) : BackgroundService
{
    private TimeSpan Every => TimeSpan.FromMinutes(ways.Get(FeedingSettings.RoomEvery));
    private bool lost, unaddressed;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        // Whether there are sensors may be said on a page at any time, so it's looked at each round.
        TimeSpan every;
        try
        {
            every = Every;
        }
        catch (InvalidOperationException e)
        {
            // Thrown from here, it would stop every part in this server.
            log.LogError(e, "The room sensors' settings can't be read, so no readings are taken");
            return;
        }

        using var timer = new PeriodicTimer(every, clock);
        do
        {
            await TakeAsync(stoppingToken);
            // Changed in Foyer's settings, it holds from the next.
            timer.Period = Every;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One round. The log says when the sensors stop answering and when they're back, not every round between.</summary>
    public async Task TakeAsync(CancellationToken ct)
    {
        try
        {
            var said = options.CurrentValue;
            if (!said.Enabled) return;
            if (string.IsNullOrWhiteSpace(said.BaseUrl))
            {
                if (!unaddressed) log.LogWarning("The room sensors are on (Ecowitt__Enabled) but Ecowitt__BaseUrl, their gateway's address, isn't set, so no readings are taken");
                unaddressed = true;
                return;
            }

            // Turned off by an adult, it does nothing of its own either.
            if (!await parts.IsOnAsync(FeedingModule.Id, ct) || !features.On(Switches.Room)) return;
            await Telemetry.RoundAsync(FeedingModule.Id, "room readings", () => SaveAsync(ct));
            if (lost) log.LogInformation("The room sensors answer again");
            lost = false;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (!lost) log.LogWarning(e, "The room sensors can't be read; trying again each round");
            lost = true;
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var readings = await scope.ServiceProvider.GetRequiredService<IEcowittClient>().GetReadingsAsync(ct);
        if (readings.Count == 0) return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var turn = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync("feeding.room", ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now - Every + TimeSpan.FromSeconds(30);
        if (await db.EnvironmentReadings.AnyAsync(r => r.RecordedAt > since, ct)) return;
        db.EnvironmentReadings.AddRange(readings.Select(r => new EnvironmentReading { RecordedAt = now, Source = "ecowitt", Channel = r.Channel, SensorName = r.Name, TemperatureCelsius = r.TemperatureCelsius, HumidityPercent = r.HumidityPercent }));
        await db.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        await changes.NotifyEnvironmentChangedAsync();
    }
}
