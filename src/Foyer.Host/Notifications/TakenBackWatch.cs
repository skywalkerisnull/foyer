using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>What a container that stopped just after a change left to take back (<see cref="TakenBack"/>). It's looked at soon after every change in the part, so there's nothing to ask about otherwise.</summary>
internal sealed class TakenBackWatch(string part, HomeDbContext db, Notifier notifier) : IDueWork
{
    public string Part => part;
    public string Name => "taken-back";

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        await notifier.TakenBackAsync(part, null, ct);
        var home = CurrentHome.Id;
        if (await db.TakenBack.AnyAsync(t => t.HouseholdId == home && t.Part == part, ct)) moments.LookAgainAt(moments.Now.AddMinutes(1));
    }
}
