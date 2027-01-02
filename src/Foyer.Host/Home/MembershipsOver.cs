using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// Somebody whose membership is over can't get in from their next request on (<see cref="Auth.PlaceHere"/>). They may never ask again, so this sees to what goes on without them: what their phones are
/// told, and what's read for them. The front's work.
/// </summary>
internal sealed class MembershipsOver(IServiceScopeFactory scopes, IZones zones, TimeProvider clock, ILogger<MembershipsOver> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync("home", "memberships over", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await RunAsync(scope.ServiceProvider, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime), stoppingToken);
                    });
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(e, "Couldn't see to those whose membership is over; trying again in a minute");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    internal static async Task RunAsync(IServiceProvider services, DateOnly today, CancellationToken ct)
    {
        var db = services.GetRequiredService<HomeDbContext>();
        // Seen to, they're as somebody who came with no role (PersonDirectory.LeftAsync).
        var gone = await db.People.Where(p => p.Subject != null && p.SignedInAsAdult != null && db.Memberships.Any(m => m.PersonId == p.Id && m.EndsOn < today)).Select(p => p.Subject!).ToListAsync(ct);
        foreach (var subject in gone) await PersonDirectory.LeftAsync(services, subject);
    }
}
