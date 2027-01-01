using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>Tells whose chore it is, or everyone with it on when it's anyone's, on the day it's for and the day before: each by choice, and each once.</summary>
public sealed class ChoreNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, Chores chores)
{
    public static NotificationKind Before { get; } = new("chore_before", "A garden chore is coming up", "The day before one of your own garden chores, or somebody booked for one, is due.", DefaultOn: false, Lead: new(1, new TimeOnly(18, 0)), GoodFor: TimeSpan.FromHours(6));
    public static NotificationKind Kind { get; } = new("chore", "A garden chore is due", "On the day one of your own garden chores, or somebody booked for one, is due.", Lead: new(0, new TimeOnly(8, 0)), GoodFor: TimeSpan.FromHours(12));

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        List<(NotificationKind Kind, IReadOnlyList<Listener> To)> kinds = [(Before, await notifier.ListenersAsync(PotagerModule.Id, Before, ct)), (Kind, await notifier.ListenersAsync(PotagerModule.Id, Kind, ct))];
        if (kinds.All(k => k.To.Count == 0)) return 0;
        var (now, today, sent) = (clock.Now, clock.Today, 0);
        foreach (var c in (await chores.NowAsync(ct)).All)
        {
            if (c.Offer.On is not { } on) continue;
            var told = sent;
            foreach (var (kind, listeners) in kinds)
                foreach (var to in listeners.Where(l => c.Its.PersonId is null || c.Its.PersonId == l.PersonId))
                {
                    var lead = to.Lead ?? kind.Lead!;
                    var at = GardenClock.At(on.AddDays(-lead.DaysBefore), lead.Time, clock.Zone);
                    if (at > now || now - at > kind.GoodFor) continue;
                    // Remembered by the day it was due, so one the weather moves from day to day is said once.
                    if (await notifier.SendOnceAsync(PotagerModule.Id, kind, to.Subject, $"{c.Its.Id}", new DateTimeOffset(c.Due.Due!.Value, TimeOnly.MinValue, TimeSpan.Zero), Say(c, on, today), ct)) sent++;
                }

            // Done, put off or removed while it was being said: whoever did that had nothing to withdraw yet.
            if (sent > told && (await db.Chores.AsNoTracking().Where(x => x.Id == c.Its.Id).Select(x => (DateTimeOffset?)x.UpdatedAt).FirstOrDefaultAsync(ct) != c.Its.UpdatedAt || await db.ChoreRecords.Where(r => r.ChoreId == c.Its.Id).OrderByDescending(r => r.RecordedAt).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct) != (c.Last is null ? null : c.Last.Id)))
                await chores.WithdrawAsync(c.Its.Id);
        }

        return sent;
    }

    internal static Notice Say(ChoreNow c, DateOnly on, DateOnly today)
    {
        var when = c.Due.Booked ? $"Booked for {JobRules.Day(on, today)}" + (c.Its.BookedWho.Length > 0 ? $", with {c.Its.BookedWho}" : "") : $"Due {JobRules.Day(on, today)}";
        var says = string.Join(" ", new[] { when + ".", c.KeepOff, c.Due.Booked ? c.Its.BookedNote : c.Offer.Says.StartsWith("Due ", StringComparison.Ordinal) ? c.Offer.Says : c.Done is { } done ? $"Last {ChoreRules.Done(c.Kind)} {JobRules.Day(done.DoneOn, today)}." : "" }.Where(t => t.Length > 0));
        // One said ahead of its day is another time round: cleared, it's still said on the day.
        return new(c.Title, says, Path(c), $"chore-{c.Its.Id}", Chores.AboutOf(c.Its.Id), on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (on > today ? " ahead" : ""));
    }

    private static string Path(ChoreNow c) => $"/potager/chores/{c.Its.Id}";
}
