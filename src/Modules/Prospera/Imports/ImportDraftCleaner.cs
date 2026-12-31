using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports;

/// <summary>
/// Drops drafts once they were kept as long as <see cref="ProsperaSettings.DraftsKept"/> says. Runs at start-up and as often as
/// <see cref="ProsperaSettings.DraftsLook"/> says; what is past its time but not yet dropped is refused all the same (<see cref="Expiry"/>).
/// </summary>
internal sealed class ImportDraftCleaner(IServiceProvider services, TimeProvider clock, ISettings settings, ILogger<ImportDraftCleaner> logger) : BackgroundService
{
    /// <summary>A draft uploaded at or before this moment has had its time.</summary>
    public static DateTimeOffset Expiry(TimeProvider clock, ISettings settings) => clock.GetUtcNow() - TimeSpan.FromHours(settings.Get(ProsperaSettings.DraftsKept));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await RoundAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                // Such as the database being away. The next round tries again; the server stays up.
                logger.LogError(ex, "Cleaning old import drafts failed.");
            }

            await Task.Delay(TimeSpan.FromMinutes(settings.Get(ProsperaSettings.DraftsLook)), clock, stoppingToken);
        }
    }

    /// <summary>Also while Prospera is turned off: people were told when an uploaded file is gone.</summary>
    public static Task RoundAsync(IServiceProvider services, CancellationToken ct) => Telemetry.RoundAsync(ProsperaModule.Id, "drop old drafts", () => CleanAsync(services, ct));

    public static async Task CleanAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var expiry = Expiry(scope.ServiceProvider.GetRequiredService<TimeProvider>(), scope.ServiceProvider.GetRequiredService<ISettings>());
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        // What a bank feed fetched waits for as long as it takes: the next fetch takes its place.
        // One that is locked is being confirmed, discarded or deleted: waiting for it could deadlock, and the next round comes soon.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var old = await db.Imports.Where(i => i.State == ImportState.Draft && i.Format != ImportFormat.Feed && i.CreatedAt <= expiry).ForUpdateSkippingHeld().Select(i => i.Id).ToListAsync(ct);
            if (old.Count > 0) await db.Imports.Where(i => old.Contains(i.Id)).ExecuteUpdateAsync(set => set.SetProperty(i => i.State, ImportState.Discarded).SetProperty(i => i.Content, (byte[]?)null), ct);
            await transaction.CommitAsync(ct);
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var old = await db.ShareReports.Where(r => r.State == ImportState.Draft && r.CreatedAt <= expiry).ForUpdateSkippingHeld().Select(r => r.Id).ToListAsync(ct);
            if (old.Count > 0) await db.ShareReports.Where(r => old.Contains(r.Id)).ExecuteUpdateAsync(set => set.SetProperty(r => r.State, ImportState.Discarded).SetProperty(r => r.Content, (byte[]?)null), ct);
            await transaction.CommitAsync(ct);
        }

        await db.ShareReportNumbers.Where(n => db.ShareReports.Any(r => r.Id == n.ShareReportId && r.State == ImportState.Discarded)).ExecuteDeleteAsync(ct);
        // A file several drafts read goes once none of them is left.
        await db.ImportFiles.Where(f => !db.Imports.Any(i => i.GroupId == f.Id && i.State == ImportState.Draft)).ExecuteDeleteAsync(ct);
    }
}
