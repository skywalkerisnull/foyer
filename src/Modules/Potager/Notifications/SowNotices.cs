using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>
/// Once a week, on the day the home chose, tells whoever wants to know what has come up to sow or plant since they were last told: from the family's list, and whatever there's good seed for. Each is named once
/// when it can go in, once in its last weeks, and once each time it's to be sown again.
/// </summary>
public sealed class SowNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, GardenConditions conditions, ISettings settings, IFeatures features, SignInRows signIns)
{
    public static NotificationKind Kind { get; } = new("plant", "Time to plant", "What can go in now, once a week, when there's something new.", Lead: new(0, new TimeOnly(8, 0)), GoodFor: TimeSpan.FromHours(12));

    private const string About = "sowing";

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var (now, today, day) = (clock.Now, clock.Today, settings.Get(GardenSettings.PlantingDay));
        var due = (await notifier.ListenersAsync(PotagerModule.Id, Kind, ct)).Where(to => (to.Lead ?? Kind.Lead!) is var lead && today.AddDays(lead.DaysBefore).DayOfWeek == day && GardenClock.At(today, lead.Time, clock.Zone) is var at && at <= now && now - at <= Kind.GoodFor).ToList();
        if (due.Count == 0) return 0;
        var (plants, ticked) = await TodaysJobs.ToSowAsync(db, await conditions.NowAsync(ct), seedsToo: features.On(Switches.Seeds), ct);
        var jobs = JobRules.Due([], plants, [], ticked, today, times: settings.Times());
        if (jobs.Count == 0) return 0;
        // Long past its season: nothing's said of it again.
        await db.SowNotices.Where(n => n.FromOn < today.AddYears(-1)).ExecuteDeleteAsync(ct);
        var told = (await db.SowNotices.AsNoTracking().ToListAsync(ct)).Select(n => (n.PlantId, n.PersonId, n.FromOn, n.LastWeeks)).ToHashSet();
        var sent = 0;
        foreach (var to in due)
        {
            var news = jobs.Where(j => !told.Contains((j.Key.About, to.PersonId, j.From, j.Pressing))).ToList();
            if (news.Count == 0) continue;
            if (!await notifier.SendOnceAsync(PotagerModule.Id, Kind, to.Subject, About, new DateTimeOffset(today, TimeOnly.MinValue, TimeSpan.Zero), Say(news, today), ct)) continue;
            sent++;
            // Held until it's kept: one removed meanwhile has nothing to keep.
            await using var held = await db.Database.BeginTransactionAsync(ct);
            await signIns.BeforeWritingAsync(to.Subject, to.PersonId, ct);
            Guid[] about = [.. news.Select(j => j.Key.About)];
            var there = await db.Plants.Where(p => about.Contains(p.Id)).OrderBy(p => p.Id).ForKeyShare().Select(p => p.Id).ToListAsync(ct);
            // First heard of in its last weeks, it needn't be said to be open as well.
            await db.InsertAllMissingAsync(news.Where(j => there.Contains(j.Key.About)).SelectMany(j => (j.Pressing ? (bool[])[false, true] : [false]).Select(last => new SowNoticeEntity { PlantId = j.Key.About, PersonId = to.PersonId, Subject = to.Subject, FromOn = j.From, LastWeeks = last })), ct);
            await held.CommitAsync(ct);
        }

        return sent;
    }

    internal static Notice Say(IReadOnlyList<DueJob> news, DateOnly today)
    {
        var title = news.Count == 1 ? news[0].Title : $"{news.Count} things to sow or plant";
        var says = news.Count == 1 ? news[0].Detail + "." : string.Join(". ", news.Take(4).Select(j => $"{j.Title}{(j.Pressing ? ", in its last weeks" : "")}")) + (news.Count > 4 ? $", and {news.Count - 4} more." : ".");
        return new(title, says, "/potager/plants", "plant", About, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}
