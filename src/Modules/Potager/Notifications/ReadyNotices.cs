using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>
/// Tells whoever wants to know that something's ready to pick, on its day or as long before as they chose. Each planting is said once to each person, unless its day is
/// changed; Foyer remembers what's been sent.
/// </summary>
public sealed class ReadyNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, Sprayings sprayings)
{
    public static NotificationKind Kind { get; } = new("ready", "Something's ready to pick", "On the day it's expected, or before.", Lead: new(0, new TimeOnly(8, 0)), GoodFor: TimeSpan.FromHours(12));

    /// <summary>What a planting that's ready is, to Foyer: in "Needs a look" and in what people are told of it.</summary>
    public static string About(string planting) => $"planting:{planting}";

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var listeners = await notifier.ListenersAsync(PotagerModule.Id, Kind, ct);
        if (listeners.Count == 0) return 0;
        var (now, zone, today) = (clock.Now, clock.Zone, clock.Today);
        // Ready, but sprayed: it's told of when the label's days are over.
        var sprayed = await sprayings.NowAsync(ct, today.AddDays(-1));
        var over = sprayed.ByPlanting.Select(p => (p.Key, On: Withholding.Last(p))).Where(p => p.On >= today.AddDays(-1)).ToDictionary(p => p.Key, p => p.On!.Value);
        Guid[] late = [.. over.Keys];
        // One picked from already needs no telling.
        var soon = (await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null && (p.ReadyOn >= today.AddDays(-1) || late.Contains(p.Id)) && p.ReadyOn <= today.AddDays(NotificationLead.MaxDays + 1) && !db.Harvests.Any(h => h.PlantingId == p.Id))
            .Select(p => new { p.Id, p.Plant.Name, Bed = (string?)p.Bed!.Name, ReadyOn = p.ReadyOn!.Value }).ToListAsync(ct)).Select(p => new { p.Id, p.Name, p.Bed, Its = p.ReadyOn, ReadyOn = over.TryGetValue(p.Id, out var on) && on > p.ReadyOn ? on : p.ReadyOn });
        var sent = 0;
        foreach (var p in soon)
        {
            var before = sent;
            foreach (var to in listeners)
            {
                var lead = to.Lead ?? Kind.Lead!;
                var due = GardenClock.At(p.ReadyOn.AddDays(-lead.DaysBefore), lead.Time, zone);
                if (due > now || now - due > Kind.GoodFor) continue;
                var unsaid = Withholding.On(today, sprayed.ByPlanting[p.Id])?.Unsaid;
                var notice = new Notice(unsaid is not null ? JobRules.CheckLabel(p.Name) : p.ReadyOn <= today ? $"{p.Name}: ready to pick" : $"{p.Name}: ready {JobRules.Day(p.ReadyOn, today)}", (p.Bed is null ? "In the garden." : $"In {p.Bed}.") + (unsaid is null ? "" : $" Sprayed {JobRules.Day(unsaid.On, today)} with {unsaid.Product}.{(p.ReadyOn > today ? $" It's expected {JobRules.Day(p.ReadyOn, today)}." : "")}"), "/potager/jobs", $"ready-{p.Id}", About(p.Id.ToString()), AttentionItem.When(p.ReadyOn, today));
                // Remembered by its day, so another time or time zone for the reminder doesn't say it twice.
                if (await notifier.SendOnceAsync(PotagerModule.Id, Kind, to.Subject, p.Id.ToString(), new DateTimeOffset(p.ReadyOn, TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) sent++;
            }

            // Picked, finished or changed while it was being said: whoever did that had nothing to withdraw yet.
            // And whoever sprayed it.
            if (sent > before && (!await db.Plantings.AnyAsync(x => x.Id == p.Id && x.FinishedOn == null && x.ReadyOn == p.Its && !db.Harvests.Any(h => h.PlantingId == x.Id), ct)
                || !(await sprayings.NowAsync(ct, today.AddDays(-1))).ByPlanting[p.Id].ToHashSet().SetEquals(sprayed.ByPlanting[p.Id]))) await notifier.WithdrawAsync(PotagerModule.Id, About(p.Id.ToString()), ct: ct);
        }

        return sent;
    }
}
