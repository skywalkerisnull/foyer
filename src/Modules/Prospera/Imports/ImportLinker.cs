using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

/// <summary>
/// Links the transfers of imports that were cut off between being saved and being linked, such as by a restart or a phone that went away, and of those that came back with what was cleared. By
/// the same rules as any import, and each only once. Runs at start-up and every five minutes.
/// </summary>
internal sealed class ImportLinker(IServiceProvider services, TimeProvider clock, ILogger<ImportLinker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        do
        {
            try
            {
                await RoundAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Linking what imports left unlinked failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Not while Prospera is turned off. The first round after does it.</summary>
    public static async Task RoundAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<IParts>().IsOnAsync(ProsperaModule.Id, ct))
        {
            await Telemetry.RoundAsync(ProsperaModule.Id, "link what imports left", () => LinkAsync(services, ct));
        }
    }

    private static async Task LinkAsync(IServiceProvider services, CancellationToken ct)
    {
        List<Guid> waiting;
        await using (var scope = services.CreateAsyncScope())
        {
            waiting = await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Imports
                .Where(i => i.LinkPending && i.State == ImportState.Confirmed).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync(ct);
        }

        List<Exception> failed = [];
        foreach (var id in waiting)
        {
            // One that fails keeps none of the others waiting.
            try
            {
                await using var scope = services.CreateAsyncScope();
                // It's part of what the person who imported them did, as it is when nothing cuts it off.
                var by = await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Changes.AsNoTracking()
                    .Where(c => c.RecordType == RecordTypes.Import && c.RecordId == id && c.Action == "confirmed")
                    .OrderByDescending(c => c.Id).Select(c => new { c.PersonId, c.PersonName }).FirstOrDefaultAsync(ct);
                scope.ServiceProvider.GetRequiredService<CurrentPerson>().GoesOnFor(by?.PersonId, by?.PersonName ?? PaymentLinker.Name);
                await scope.ServiceProvider.GetRequiredService<PaymentLinker>().LinkImportAsync(id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(ex);
            }
        }

        if (failed.Count > 0) throw new AggregateException(failed);
    }
}
