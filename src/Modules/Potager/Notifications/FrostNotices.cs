using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>Tells whoever wants to know that a frost is likely, when something in the garden needs saving from it. Once a night, and taken back when the forecast changes or there's nothing left to save.</summary>
public sealed class FrostNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, Frosts frosts)
{
    /// <summary>In the afternoon: there's light to do it by.</summary>
    public static NotificationKind Kind { get; } = new("frost", "Frost tonight", "When one's likely and something growing would be harmed.", Lead: new(0, new TimeOnly(16, 0)), GoodFor: TimeSpan.FromHours(6));

    /// <summary>To Foyer: in "Needs a look" and in what people are told. Each night is another occasion.</summary>
    public const string About = "frost";

    public static string Occasion(DateOnly night) => night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var (now, today) = (clock.Now, clock.Today);
        var told = await db.FrostNights.AsNoTracking().Select(n => n.Night).ToListAsync(ct);
        var due = (await notifier.ListenersAsync(PotagerModule.Id, Kind, ct)).Select(to => (To: to, Lead: to.Lead ?? Kind.Lead!))
            .Where(l => GardenClock.At(today, l.Lead.Time, clock.Zone) is var at && at <= now && now - at <= Kind.GoodFor).Select(l => (l.To, Night: today.AddDays(l.Lead.DaysBefore))).ToList();
        DateOnly[] nights = [.. told.Concat(due.Select(d => d.Night)).Distinct()];
        if (nights.Length == 0) return 0;
        var likely = (await frosts.OnAsync(nights, ct)).Nights;
        var over = FrostWatch.NightOf(now, clock.Zone);
        foreach (var night in told.Where(n => n < over || (likely.TryGetValue(n, out var frost) && frost is null)))
        {
            await notifier.WithdrawAsync(PotagerModule.Id, About, Occasion(night), ct);
            await db.FrostNights.Where(n => n.Night == night).ExecuteDeleteAsync(ct);
        }

        var sent = 0;
        foreach (var (to, night) in due)
        {
            if (likely.GetValueOrDefault(night) is not { } frost) continue;
            var notice = new Notice(FrostWatch.Title(frost, today), FrostWatch.Detail(frost), "/potager/garden", About, About, Occasion(night));
            // Before it's said, so that it can always be taken back.
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.frost_nights (night) VALUES ({night}) ON CONFLICT DO NOTHING", ct);
            if (await notifier.SendOnceAsync(PotagerModule.Id, Kind, to.Subject, About, new DateTimeOffset(night, TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) sent++;
        }

        return sent;
    }
}
