using Microsoft.EntityFrameworkCore;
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
        // What a bank feed fetched waits for as long as it takes: the next fetch takes its place.
        // One that is locked is being confirmed, discarded or deleted: waiting for it could deadlock, and the next round comes soon.
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync(
            $"""
            UPDATE imports SET state = 'Discarded', content = NULL
            WHERE id IN (SELECT id FROM imports WHERE state = 'Draft' AND format <> 'Feed' AND created_at <= {expiry} FOR UPDATE SKIP LOCKED)
            """, ct);
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync(
            $"""
            UPDATE share_reports SET state = 'Discarded', content = NULL
            WHERE id IN (SELECT id FROM share_reports WHERE state = 'Draft' AND created_at <= {expiry} FOR UPDATE SKIP LOCKED)
            """, ct);
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync(
            $"DELETE FROM share_report_numbers n USING share_reports r WHERE r.id = n.share_report_id AND r.state = 'Discarded'", ct);
        // A file several drafts read goes once none of them is left.
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync(
            $"DELETE FROM import_files WHERE NOT EXISTS (SELECT 1 FROM imports WHERE imports.group_id = import_files.id AND imports.state = 'Draft')", ct);
    }
}
