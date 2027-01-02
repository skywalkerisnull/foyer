using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// Somebody whose membership is over can't get in from their next request on (<see cref="Auth.PlaceHere"/>). They may never ask again, so this sees to what goes on without them: what their phones are
/// told, and what's read for them. The front's work.
/// </summary>
internal sealed class MembershipsOver(IServiceProvider services, IZones zones) : IDueWork
{
    public string Part => ModuleSet.Home;
    public string Name => "memberships-over";

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        var here = TimeZoneInfo.ConvertTime(moments.Now, zones.Home);
        var today = DateOnly.FromDateTime(here.DateTime);
        await RunAsync(services, today, ct);
        // As the next one's last day ends. An hour early, where the clocks go back that night, it only looks again.
        if (await services.GetRequiredService<HomeDbContext>().Memberships.Where(m => m.EndsOn >= today).MinAsync(m => m.EndsOn, ct) is { } last)
            moments.LookAgainAt(moments.Now + (last.AddDays(1).ToDateTime(default) - here.DateTime));
    }

    internal static async Task RunAsync(IServiceProvider services, DateOnly today, CancellationToken ct)
    {
        var db = services.GetRequiredService<HomeDbContext>();
        // Seen to, they're as somebody who came with no role (PersonDirectory.LeftAsync).
        var gone = await db.People.Where(p => p.Subject != null && p.SignedInAsAdult != null && db.Memberships.Any(m => m.PersonId == p.Id && m.EndsOn < today)).Select(p => p.Subject!).ToListAsync(ct);
        foreach (var subject in gone) await PersonDirectory.LeftAsync(services, subject);
    }
}
