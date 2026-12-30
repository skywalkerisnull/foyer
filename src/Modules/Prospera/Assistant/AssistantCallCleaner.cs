using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Assistant;

/// <summary>Removes the record of what assistants asked for after <see cref="ProsperaSettings.CallsKept"/> days. Runs at start-up and every hour.</summary>
internal sealed class AssistantCallCleaner(IServiceProvider services, TimeProvider clock, ILogger<AssistantCallCleaner> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await RoundAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Cleaning the assistants' call record failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Not while Prospera is turned off. What is past its time then goes in the first round after.</summary>
    public static async Task RoundAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<IParts>().IsOnAsync(ProsperaModule.Id, ct))
        {
            await Telemetry.RoundAsync(ProsperaModule.Id, "forget old assistant calls", () => CleanAsync(services, ct));
        }
    }

    public static async Task CleanAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var before = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-scope.ServiceProvider.GetRequiredService<ISettings>().Get(ProsperaSettings.CallsKept));
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().AssistantCalls.Where(c => c.At <= before).ExecuteDeleteAsync(ct);
    }
}
