namespace Potager.Notifications;

/// <summary>Looks every so often (<see cref="Rules.GardenSettings.NoticesLook"/>): people choose the time to the minute.</summary>
internal sealed class NoticeWorker(IServiceScopeFactory scopes, TimeProvider clock, ISettings settings, ILogger<NoticeWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(settings.Get(Rules.GardenSettings.NoticesLook, Whom.Platform), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                timer.Period = settings.Get(Rules.GardenSettings.NoticesLook, Whom.Platform);
                await RoundAsync("ready notices", s => s.GetRequiredService<ReadyNotices>().RunOnceAsync(stoppingToken), stoppingToken);
                await RoundAsync("fill notices", s => s.GetRequiredService<FillNotices>().RunOnceAsync(stoppingToken), stoppingToken);
                await RoundAsync("frost notices", s => s.GetRequiredService<FrostNotices>().RunOnceAsync(stoppingToken), stoppingToken);
                await RoundAsync("sowing notices", s => s.GetRequiredService<SowNotices>().RunOnceAsync(stoppingToken), stoppingToken);
                await RoundAsync("spray notices", s => s.GetRequiredService<SprayNotices>().RunOnceAsync(stoppingToken), stoppingToken);
                await RoundAsync("chore notices", s => s.GetRequiredService<ChoreNotices>().RunOnceAsync(stoppingToken), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One that fails is tried again next time, and doesn't hold up the others.</summary>
    private async Task RoundAsync(string what, Func<IServiceProvider, Task> run, CancellationToken stopping)
    {
        try
        {
            await Telemetry.RoundAsync(PotagerModule.Id, what, async () =>
            {
                await using var scope = scopes.CreateAsyncScope();
                await run(scope.ServiceProvider);
            });
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            log.LogWarning(e, "Working out the {What} failed; trying again next time.", what);
        }
    }
}
