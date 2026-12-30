using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Web;

/// <summary>Forgets which forms were sent after <see cref="ProsperaSettings.SentFormsKept"/> days. Runs at start-up and every hour.</summary>
internal sealed class SentFormCleaner(IServiceProvider services, TimeProvider clock, ILogger<SentFormCleaner> logger) : BackgroundService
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
                logger.LogError(ex, "Forgetting old sent forms failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Not while Prospera is turned off. What is past its time then goes in the first round after.</summary>
    public static async Task RoundAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        if (!await scope.ServiceProvider.GetRequiredService<IParts>().IsOnAsync(ProsperaModule.Id, ct)) return;
        var before = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-scope.ServiceProvider.GetRequiredService<ISettings>().Get(ProsperaSettings.SentFormsKept));
        await Telemetry.RoundAsync(ProsperaModule.Id, "forget old sent forms", () => scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().SentForms.Where(s => s.At <= before).ExecuteDeleteAsync(ct));
    }
}
