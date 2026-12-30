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
    /// <summary>10 minutes after the first, then 20, and so on: 21 hours in all.</summary>
    internal const int TriesMost = 8;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        do
        {
            try
            {
                await RoundAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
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
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            waiting = await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Imports
                .Where(i => i.LinkDue <= now && i.State == ImportState.Confirmed).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync(ct);
        }

        foreach (var id in waiting)
        {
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
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // It keeps none of the others waiting.
                await LaterAsync(services, id, ex, ct);
            }
        }
    }

    /// <summary>Twice as long after each failure, since each try holds every account. The last is after about a day.</summary>
    private static async Task LaterAsync(IServiceProvider services, Guid id, Exception failure, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<ImportLinker>>();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        var tries = await db.Imports.Where(i => i.Id == id).Select(i => i.LinkTries + 1).SingleOrDefaultAsync(ct);
        DateTimeOffset? next = tries < TriesMost ? scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() + TimeSpan.FromMinutes(5 << tries) : null;
        await db.Imports.Where(i => i.Id == id && i.LinkDue != null).ExecuteUpdateAsync(set => set.SetProperty(i => i.LinkDue, next).SetProperty(i => i.LinkTries, (short)tries), ct);
        if (next is null) logger.LogError(failure, "Linking the transfers of import {Import} failed {Tries} times, and isn't tried again. Transfers asks about them.", id, tries);
        else logger.LogWarning(failure, "Linking the transfers of import {Import} failed. It is tried again later.", id);
    }
}
