using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;
using Mise.Server.Notifications;

namespace Mise.Server.Cooking;

/// <summary>
/// Someone cleared "Pasta is done" from their list: that dismisses the timer, as any member may do on any screen. Not when they emptied the whole list, opened it, or put it back: then
/// nobody has said the pan is off the heat, and it rings on. A cook session's own timers are steps of what its cooks are doing, and stay theirs to stop.
/// </summary>
public sealed class KitchenTimerNews(MiseDbContext db, Listeners listeners, CookSessionNotifier notifier, TimeProvider clock) : IHearsBack
{
    public string Module => MiseModule.Id;

    public async Task HeardAsync(HeardBack news, CancellationToken ct)
    {
        if (news.What != Did.Cleared || !news.About.StartsWith("timer:", StringComparison.Ordinal) || !Guid.TryParse(news.About["timer:".Length..], out var id)) return;
        KitchenTimerEntity? timer;
        KitchenTimerChange outcome;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            timer = await db.KitchenTimers.FromSql($"SELECT * FROM kitchen_timers WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
            if (timer is null) return;
            outcome = KitchenTimers.Heard(timer, news.Occasion, KitchenTimers.ToMicroseconds(clock.GetUtcNow()));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (outcome == KitchenTimerChange.Changed) await notifier.TimersChangedAsync(timer.CookSessionId, KitchenTimers.Stamp(timer.UpdatedAt));
        // Told again after it stopped halfway, this is still to do.
        if (timer.EndsAt is not { } end || KitchenTimers.Occasion(end) != news.Occasion) await listeners.WithdrawAsync(news.About, news.Occasion);
    }
}
