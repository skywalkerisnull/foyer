using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports;

/// <summary>
/// Drops drafts a day after they were uploaded. Runs at start-up and every ten minutes; what is past its day but not yet
/// dropped is refused all the same (<see cref="Expiry"/>).
/// </summary>
internal sealed class ImportDraftCleaner(IServiceProvider services, TimeProvider clock, ILogger<ImportDraftCleaner> logger) : BackgroundService
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);

    /// <summary>A draft uploaded at or before this moment has had its day.</summary>
    public static DateTimeOffset Expiry(TimeProvider clock) => clock.GetUtcNow() - KeptFor;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), clock);
        do
        {
            try
            {
                await RoundAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Such as the database being away. The next round tries again; the server stays up.
                logger.LogError(ex, "Cleaning old import drafts failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Also while Prospera is turned off: people were told that an uploaded file is gone after a day.</summary>
    public static Task RoundAsync(IServiceProvider services, CancellationToken ct) => Telemetry.RoundAsync(ProsperaModule.Id, "drop old drafts", () => CleanAsync(services, ct));

    public static async Task CleanAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var expiry = Expiry(scope.ServiceProvider.GetRequiredService<TimeProvider>());
        // One that is locked is being confirmed, discarded or deleted: waiting for it could deadlock, and the next round comes soon.
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync(
            $"""
            UPDATE imports SET state = 'Discarded', content = NULL
            WHERE id IN (SELECT id FROM imports WHERE state = 'Draft' AND created_at <= {expiry} FOR UPDATE SKIP LOCKED)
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
