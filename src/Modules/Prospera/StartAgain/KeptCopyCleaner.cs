using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.StartAgain;

/// <summary>
/// Deletes what was cleared once its days are over, which were settled when it was made. Runs at start-up and every ten minutes; what is past its time but still there can't be put
/// back all the same.
/// </summary>
internal sealed class KeptCopyCleaner(IServiceProvider services, TimeProvider clock, ILogger<KeptCopyCleaner> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), clock);
        do
        {
            try
            {
                await RoundAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Deleting what was cleared from Prospera failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Also while Prospera is turned off: people were told that it is gone for good after that.</summary>
    public static Task RoundAsync(IServiceProvider services, CancellationToken ct) => Telemetry.RoundAsync(ProsperaModule.Id, "delete what was cleared", () => CleanAsync(services, ct));

    private static async Task CleanAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!await db.StartAgains.AnyAsync(s => s.GoneAt == null && s.KeptUntil <= now, ct) && !await db.KeptTables.AnyAsync(t => !db.StartAgains.Any(s => s.Id == t.CopyId && s.GoneAt == null), ct)) return;
        var copies = scope.ServiceProvider.GetRequiredService<KeptCopies>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await copies.TakeTurnAsync(ct);
            await copies.DropLeftAsync(ct);
            foreach (var past in await db.StartAgains.Where(s => s.GoneAt == null && s.KeptUntil <= now).ToListAsync(ct))
            {
                await copies.DropAsync(past.Id, ct);
                past.GoneAt = now;
            }
        }
        catch (ProsperaBusyException)
        {
            return; // Such as while the nightly backup reads them. The next round comes soon, and does it all.
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
