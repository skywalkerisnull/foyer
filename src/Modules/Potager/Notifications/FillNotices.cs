using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>
/// Tells whoever wants to know that wicking boxes need filling, at the time they chose: once when a box is low, or will be by the next day, and once more when it's
/// probably empty. All of a morning's boxes are said together. What's been said is remembered with the fill it follows, so filling a box starts it again, and so does its being well above low for any other reason.
/// </summary>
public sealed class FillNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, Boxes boxes, IFeatures features, SignInRows signIns)
{
    public static NotificationKind Kind { get; } = new("fill", "A wicking box needs filling", "When we think it's low, and again if it's probably empty.", Lead: new(0, new TimeOnly(7, 0)), GoodFor: TimeSpan.FromHours(12), Feature: Switches.Wicking);

    /// <summary>What boxes to fill are, all of them together, to Foyer: in "Needs a look" and in what people are told.</summary>
    public const string About = "boxes";

    /// <summary>Another when one more needs filling and when one more is probably empty, so whoever cleared it sees it again then, and not each day.</summary>
    public static string Occasion(IEnumerable<(DateTimeOffset From, DateTimeOffset? WorseFrom)> boxes)
    {
        var all = boxes.ToList();
        return all.Max(b => b.From).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + (all.Max(b => b.WorseFrom) is { } empty ? $" empty {empty.ToUnixTimeMilliseconds()}" : "");
    }

    public static string Title(IReadOnlyList<string> names) => JobRules.Fills + (names.Count > 3 ? $"{names.Count} wicking boxes" : JobRules.List(names));

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (!await db.Beds.AnyAsync(b => b.ReservoirLitres != null, ct)) return 0;
        if (!features.On(Switches.Wicking))
        {
            await boxes.UnwatchAsync(ct);
            return 0;
        }

        var (at, today) = (clock.Now, clock.Today);
        var now = await boxes.NowAsync(ct);
        var all = now.All.Values.Where(b => b is { Began: not null, Level: not null }).OrderBy(b => b.Bed.NameKey, StringComparer.Ordinal).ToList();
        if (all.Count == 0) return 0;
        var better = await MarkAsync(all, today, ct);
        var listeners = await notifier.ListenersAsync(PotagerModule.Id, Kind, ct);
        Guid[] fills = [.. all.Select(b => b.Began!.Id)];
        var told = (await db.FillNotices.AsNoTracking().Where(n => fills.Contains(n.FillId)).ToListAsync(ct)).Select(n => (n.FillId, n.PersonId, n.Empty)).ToHashSet();
        foreach (var to in listeners)
        {
            // Whatever the time: it may be low again by the next one.
            Guid[] well = [.. all.Where(b => told.Any(t => t.FillId == b.Began!.Id && t.PersonId == to.PersonId) && Reservoir.IsWell(b.Level!, (to.Lead ?? Kind.Lead!).DaysBefore, today)).Select(b => b.Began!.Id)];
            if (well.Length == 0) continue;
            await db.FillNotices.Where(n => n.PersonId == to.PersonId && well.Contains(n.FillId)).ExecuteDeleteAsync(ct);
            told.RemoveWhere(t => t.PersonId == to.PersonId && well.Contains(t.FillId));
            better = true;
        }

        // Before anything's said, or that would go too. The others that need it are still in "Needs a look".
        if (better) await notifier.WithdrawAsync(PotagerModule.Id, About, ct: ct);
        List<BoxNow> said = [];
        var sent = 0;
        foreach (var to in listeners)
        {
            var lead = to.Lead ?? Kind.Lead!;
            var due = GardenClock.At(today, lead.Time, clock.Zone);
            if (due > at || at - due > Kind.GoodFor) continue;
            var wanting = all.Where(b => b.Level!.FillBy is { } by && by.AddDays(-lead.DaysBefore) <= today).ToList();
            if (wanting.All(b => told.Contains((b.Began!.Id, to.PersonId, b.Level!.Empty)))) continue;
            // Every box that wants it, though only one is new: it's one trip with the hose.
            // One told ahead isn't low yet: another on another day is something new.
            var occasion = Occasion(wanting.Select(b => (b.Began!.LowFrom ?? GardenClock.At(today, TimeOnly.MinValue, clock.Zone), b.Began.EmptyFrom))) + (wanting.Any(b => b.Level!.FillBy > today) ? " ahead" : "");
            var notice = new Notice(Title([.. wanting.Select(b => b.Bed.Name)]),
                string.Join(". ", wanting.Select(b => $"{JobRules.In(b.Bed.Name, now.Areas.Of(b.Bed))}: {Reservoir.About(b.Level!.Left)}")) + (wanting.Any(b => b.Level!.Hot is not null) ? ". Hot days coming." : "."),
                wanting.Count == 1 ? $"/potager/beds/{wanting[0].Bed.Id}" : "/potager/jobs", "fill", About, occasion);
            if (!await notifier.SendOnceAsync(PotagerModule.Id, Kind, to.Subject, "boxes", new DateTimeOffset(today, TimeOnly.MinValue, TimeSpan.Zero), notice, ct)) continue;
            sent++;
            said.AddRange(wanting);
            // Held until it's kept: one removed meanwhile has nothing to keep.
            await using var held = await db.Database.BeginTransactionAsync(ct);
            await signIns.BeforeWritingAsync(to.Subject, to.PersonId, ct);
            Guid[] began = [.. wanting.Select(b => b.Began!.Id)];
            var there = await db.Fills.Where(f => began.Contains(f.Id)).OrderBy(f => f.Id).ForKeyShare().Select(f => f.Id).ToListAsync(ct);
            // One that's empty needn't be said to be low as well, if a little rain falls on it.
            await db.InsertAllMissingAsync(wanting.Where(b => there.Contains(b.Began!.Id)).SelectMany(b => (b.Level!.Empty ? (bool[])[false, true] : [false]).Select(empty => new FillNoticeEntity { FillId = b.Began!.Id, PersonId = to.PersonId, Subject = to.Subject, Empty = empty })), ct);
            await held.CommitAsync(ct);
        }

        // Filled, looked at or removed while it was being said: whoever did that had nothing to withdraw yet.
        if (sent > 0 && (await boxes.NowAsync(ct)).All is var after && said.Any(b => after.GetValueOrDefault(b.Bed.Id)?.Last?.Id != b.Last!.Id)) await notifier.WithdrawAsync(PotagerModule.Id, About, ct: ct);
        return sent;
    }

    /// <summary>Keeps when each was first low and first empty, for as long as it isn't well again. True when one is.</summary>
    private async Task<bool> MarkAsync(IReadOnlyList<BoxNow> all, DateOnly today, CancellationToken ct)
    {
        var better = false;
        foreach (var b in all)
        {
            var (began, level) = (b.Began!, b.Level!);
            var well = began.LowFrom is not null && Reservoir.IsWell(level, 0, today);
            DateTimeOffset? low = well ? null : began.LowFrom ?? (level.FillBy <= today ? Revisions.At(clock.Now) : null);
            var empty = well ? null : began.EmptyFrom ?? (level.Empty ? Revisions.At(clock.Now) : null);
            if ((low, empty) == (began.LowFrom, began.EmptyFrom)) continue;
            await db.Fills.Where(f => f.Id == began.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.LowFrom, low).SetProperty(f => f.EmptyFrom, empty), ct);
            (began.LowFrom, began.EmptyFrom) = (low, empty);
            better |= well;
        }

        return better;
    }
}
