using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>Tells whoever wants to know that a frost is likely, when something in the garden needs saving from it. Taken back when the forecast is clearly warmer or there's nothing left to save, and told once more if it comes back.</summary>
public sealed class FrostNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, Frosts frosts)
{
    /// <summary>In the afternoon: there's light to do it by.</summary>
    public static NotificationKind Kind { get; } = new("frost", "Frost tonight", "When one's likely and something growing would be harmed.", Lead: new(0, new TimeOnly(16, 0)), GoodFor: TimeSpan.FromHours(6)) { AnyHour = true };

    /// <summary>To Foyer: in "Needs a look" and in what people are told. Each night is another occasion.</summary>
    public const string About = "frost";

    public static string Occasion(DateOnly night) => night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var (now, today) = (clock.Now, clock.Today);
        var told = await db.FrostNights.AsNoTracking().ToListAsync(ct);
        var listening = await notifier.ListenersAsync(PotagerModule.Id, Kind, ct);
        var due = listening.Select(to => (To: to, Lead: to.Lead ?? Kind.Lead!)).Where(l => GardenClock.At(today, l.Lead.Time, clock.Zone) is var at && at <= now && now - at <= Kind.GoodFor).Select(l => (l.To.Subject, Night: today.AddDays(l.Lead.DaysBefore))).ToList();
        DateOnly[] nights = [.. told.Select(t => t.Night).Concat(due.Select(d => d.Night)).Distinct()];
        if (nights.Length == 0) return 0;
        var known = (await frosts.OnAsync(nights, ct)).Nights;
        var over = FrostWatch.NightOf(now, clock.Zone);
        foreach (var its in told.GroupBy(t => t.Night).Where(g => g.Key < over || (known.GetValueOrDefault(g.Key) is { Off: true } && g.Any(t => !t.CalledOff))))
        {
            await notifier.WithdrawAsync(PotagerModule.Id, About, Occasion(its.Key), ct);
            if (its.Key < over) await db.FrostNights.Where(n => n.Night == its.Key).ExecuteDeleteAsync(ct);
            else await db.FrostNights.Where(n => n.Night == its.Key).ExecuteUpdateAsync(s => s.SetProperty(n => n.CalledOff, true), ct);
        }

        // Whoever was told and then told it was off hears that it's back, whatever the time. Not a third time: a forecast that wavers that much isn't worth it.
        var back = told.Where(t => t is { CalledOff: true, Again: false } && t.Night >= over && listening.Any(l => l.Subject == t.Subject)).Select(t => (t.Subject, t.Night, Again: true));
        var first = due.Where(d => !told.Any(t => t.Night == d.Night && t.Subject == d.Subject)).Select(d => (d.Subject, d.Night, Again: false));
        var sent = 0;
        foreach (var (subject, night, again) in back.Concat(first).ToList())
        {
            if (known.GetValueOrDefault(night)?.Frost is not { } frost) continue;
            var notice = new Notice(FrostWatch.Title(frost, today), FrostWatch.Detail(frost), "/potager/garden", About, About, Occasion(night));
            // Before it's said, so that it can always be taken back.
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.frost_nights (night, subject, called_off, again) VALUES ({night}, {subject}, false, {again}) ON CONFLICT (night, subject) DO UPDATE SET called_off = false, again = EXCLUDED.again", ct);
            // What's been sent stays sent though it's taken back, so the second time is due at another.
            if (await notifier.SendOnceAsync(PotagerModule.Id, Kind, subject, About, new DateTimeOffset(night, again ? new TimeOnly(0, 1) : TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) sent++;
        }

        return sent;
    }
}
