using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports;

/// <summary>Drops drafts a day after they were uploaded, so no bank file is kept for longer. Runs at start-up and each hour.</summary>
internal sealed class ImportDraftCleaner(IServiceProvider services, TimeProvider clock, ILogger<ImportDraftCleaner> logger) : BackgroundService
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);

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
                // Such as the database being away. The next hour tries again; the server stays up.
                logger.LogError("Cleaning old import drafts failed: {Failure}", SafeFailures.Describe(ex));
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static async Task CleanAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var before = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() - KeptFor;
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Imports
            .Where(i => i.State == ImportState.Draft && i.CreatedAt < before)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.State, ImportState.Discarded).SetProperty(i => i.Content, (byte[]?)null), ct);
    }
}
