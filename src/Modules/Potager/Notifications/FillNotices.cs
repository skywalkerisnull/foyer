using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>
/// Tells whoever wants to know that wicking boxes need filling, at the time they chose: once when a box is low, or will be by the next day, and once more when it's
/// probably empty. All of a morning's boxes are said together. What's been said is remembered with the fill it follows, so filling a box starts it again, and so does its being well above low for any other reason.
/// </summary>
public sealed class FillNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, Boxes boxes)
{
    public static NotificationKind Kind { get; } = new("fill", "A wicking box needs filling", "When we think it's low, and again if it's probably empty.", Lead: new(0, new TimeOnly(7, 0)), GoodFor: TimeSpan.FromHours(12));

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var listeners = await notifier.ListenersAsync(PotagerModule.Id, Kind, ct);
        if (listeners.Count == 0 || !await db.Beds.AnyAsync(b => b.ReservoirLitres != null, ct)) return 0;
        var (at, today) = (clock.Now, clock.Today);
        var now = await boxes.NowAsync(ct);
        var all = now.All.Values.Where(b => b is { Began: not null, Level: not null }).OrderBy(b => b.Bed.NameKey, StringComparer.Ordinal).ToList();
        if (all.Count == 0) return 0;
        Guid[] fills = [.. all.Select(b => b.Began!.Id)];
        var told = (await db.FillNotices.AsNoTracking().Where(n => fills.Contains(n.FillId)).ToListAsync(ct)).Select(n => (n.FillId, n.Subject, n.Empty)).ToHashSet();
        var sent = 0;
        foreach (var to in listeners)
        {
            var lead = to.Lead ?? Kind.Lead!;
            // Whatever the time: it may be low again by the next one.
            Guid[] well = [.. all.Where(b => told.Any(t => t.FillId == b.Began!.Id && t.Subject == to.Subject) && Reservoir.IsWell(b.Level!, lead.DaysBefore, today)).Select(b => b.Began!.Id)];
            if (well.Length > 0)
            {
                await db.FillNotices.Where(n => n.Subject == to.Subject && well.Contains(n.FillId)).ExecuteDeleteAsync(ct);
                told.RemoveWhere(t => t.Subject == to.Subject && well.Contains(t.FillId));
            }

            var due = GardenClock.At(today, lead.Time, clock.Zone);
            if (due > at || at - due > Kind.GoodFor) continue;
            var wanting = all.Where(b => b.Level!.FillBy is { } by && by.AddDays(-lead.DaysBefore) <= today).ToList();
            var fresh = wanting.Where(b => !told.Contains((b.Began!.Id, to.Subject, b.Level!.Empty))).ToList();
            if (fresh.Count == 0) continue;
            // Every box that wants it, though only one is new: it's one trip with the hose.
            var names = wanting.Select(b => b.Bed.Name).ToList();
            var notice = new Notice($"Fill {(names.Count == 1 ? names[0] : string.Join(", ", names[..^1]) + " and " + names[^1])}",
                string.Join(". ", wanting.Select(b => $"{JobRules.In(b.Bed.Name, now.Areas.Of(b.Bed))}: {Reservoir.About(b.Level!.Left)}")) + (wanting.Any(b => b.Level!.Hot is not null) ? ". Hot days coming." : "."), names.Count == 1 ? $"/potager/beds/{wanting[0].Bed.Id}" : "/potager/jobs", "fill");
            if (!await notifier.SendOnceAsync(PotagerModule.Id, Kind, to.Subject, "boxes", new DateTimeOffset(today, TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) continue;
            sent++;
            // One that's empty needn't be said to be low as well, if a little rain falls on it.
            foreach (var b in wanting)
                foreach (var empty in b.Level!.Empty ? (bool[])[false, true] : [false])
                    await db.Database.ExecuteSqlAsync($"INSERT INTO potager.fill_notices (fill_id, subject, empty) SELECT id, {to.Subject}, {empty} FROM potager.fills WHERE id = {b.Began!.Id} ON CONFLICT DO NOTHING", ct);
        }

        return sent;
    }
}
