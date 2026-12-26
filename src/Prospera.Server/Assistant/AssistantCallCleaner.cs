using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Assistant;

/// <summary>Removes the record of what assistants asked for after 90 days. Runs at start-up and every hour.</summary>
internal sealed class AssistantCallCleaner(IServiceProvider services, TimeProvider clock, ILogger<AssistantCallCleaner> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await CleanAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError("Cleaning the assistants' call record failed: {Failure}", SafeFailures.Describe(ex));
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static async Task CleanAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var before = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() - AssistantCallEntity.KeptFor;
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().AssistantCalls.Where(c => c.At <= before).ExecuteDeleteAsync(ct);
    }
}
