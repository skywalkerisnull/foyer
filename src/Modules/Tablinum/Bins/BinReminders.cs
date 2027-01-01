using Microsoft.EntityFrameworkCore;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Upkeep;
using Tablinum.Web;

namespace Tablinum.Bins;

/// <summary>What's said of bins, and when: the evening before, and on the day to bring them in. Nothing once the day has gone.</summary>
public static class BinReminders
{
    private static readonly TimeSpan Usual = TablinumSettings.StillWorth.Usually();

    // When is the home's to choose, with whether it's said at all. Each person's switch is about their own phone.
    public static readonly NotificationKind Out = new("bins_out", "Bins to put out", "The evening before they're collected. Goes to whose turn it is, or to everyone. It goes for everybody once somebody says they're out.", GoodFor: Usual, ListedFor: Usual);
    public static readonly NotificationKind In = new("bins_in", "Bins to bring in", "On the day they're collected, when the home has asked for it.", GoodFor: TimeSpan.FromHours(4), ListedFor: TimeSpan.FromHours(4));

    /// <summary>The evening before, until the truck's day is over.</summary>
    public static bool IsTimeOut(DateOnly day, TimeOnly at, TimeZoneInfo zone, DateTimeOffset now) => now >= Reminders.At(day, new(1, at), zone) && Here(now, zone) <= day;
    public static bool IsTimeIn(DateOnly day, TimeOnly at, TimeZoneInfo zone, DateTimeOffset now) => now >= Reminders.At(day, new(0, at), zone) && Here(now, zone) == day;

    private static DateOnly Here(DateTimeOffset now, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
}

/// <summary>One look at whether there's anything to say. Run with the upkeep's own (<see cref="ReminderRound"/>).</summary>
public sealed class BinRound(TablinumDbContext db, BinReader bins, INotifier notifier, HomeClock clock, ISettings settings)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var (remind, bringIn) = (settings.Get(BinSettings.Remind), settings.Get(BinSettings.BringIn));
        if (!remind && !bringIn) return 0;
        var (now, zone, today, worth) = (clock.Now, clock.Zone, clock.Today, settings.Get(TablinumSettings.StillWorth, Whom.Platform));
        var all = await bins.BinsAsync(ct);
        var sent = 0;
        foreach (var day in (await bins.DaysAsync(all, today, today.AddDays(1), null, ct)).Days)
        {
            var on = Text.Date(day.Day)!.Value;
            var (outAt, inAt) = (settings.Get(BinSettings.RemindAt), settings.Get(BinSettings.BringInAt));
            if (remind && !day.Out && BinReminders.IsTimeOut(on, outAt, zone, now) && now < Reminders.At(on, new(1, outAt), zone) + worth)
            {
                // True whenever it's read: the evening before, or that morning.
                var title = day.Names.Length > 0 ? $"Bins out: {Text.InSentence(day.Names)}" : $"Bins out if full: {Text.InSentence(day.IfFull)}";
                var body = $"Collected on {on.ToString("dddd", System.Globalization.CultureInfo.GetCultureInfo("en-AU"))}.{(day.Names.Length > 0 && day.IfFull.Length > 0 ? $" {day.IfFull} only if full." : "")}{(day.PersonId.Length > 0 ? " It's your turn." : "")}";
                if (await TellAsync(BinReminders.Out, day.PersonId, on, new(title, body, "/tablinum/bins", "bins-" + day.Day, BinWords.About(on), day.Day))
                    && await db.BinsOut.AnyAsync(o => o.Day == on, ct)) await notifier.WithdrawAsync(TablinumModule.Id, BinWords.About(on), ct: ct);
            }

            if (bringIn && day is { Out: true, In: false } && BinReminders.IsTimeIn(on, inAt, zone, now))
            {
                if (await TellAsync(BinReminders.In, day.PersonId, on, new("Bring the bins in", $"{BinWords.Which(day.Names, day.IfFull)}.", "/tablinum/bins", "bins-" + day.Day, BinWords.AboutIn(on), day.Day))
                    && await db.BinsOut.AnyAsync(o => o.Day == on && o.InAt != null, ct)) await notifier.WithdrawAsync(TablinumModule.Id, BinWords.AboutIn(on), ct: ct);
            }
        }

        return sent;

        async Task<bool> TellAsync(NotificationKind kind, string person, DateOnly day, Notice notice)
        {
            var before = sent;
            foreach (var to in (await notifier.ListenersAsync(TablinumModule.Id, kind, ct)).Where(l => person.Length == 0 || l.PersonId.ToString() == person))
            {
                if (await notifier.SendOnceAsync(TablinumModule.Id, kind, to.Subject, "bins", new DateTimeOffset(day, TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) sent++;
            }

            return sent > before;
        }
    }
}
