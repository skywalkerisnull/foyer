using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <remarks>For medicines too: what was ticked with a feed counts towards when that medicine may next be given.</remarks>
[Authorize(Policy = Policies.Member), AnyFeature(Switches.VitaminD, Switches.Medicines)]
internal sealed class VitaminDGrpcService(Records records, IDbContextFactory<FeedingContext> contexts, Ways ways) : VitaminDService.VitaminDServiceBase
{
    public override async Task<GetVitaminDResponse> GetVitaminD(GetVitaminDRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        problems.Unless(LocalTimes.TryZone(request.TimeZone, out var zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        problems.ThrowIfAny();

        var (today, count) = (LocalTimes.DayOf(records.Now, zone), ways.Get(FeedingSettings.VitaminDDays));
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var given = await GivenAsync(db, today.AddDays(1 - count), today, zone, context.CancellationToken);
        var (from, to) = (LocalTimes.StartOf(today, zone), LocalTimes.StartOf(today.AddDays(1), zone));
        var theirs = await MedicationService.TheirsAsync(db, context.CancellationToken);
        var called = (await db.Medicines.OrderBy(m => m.SortOrder).ThenBy(m => m.Name).Select(m => new { m.Id, m.Name }).ToListAsync(context.CancellationToken)).Where(m => MedicineNames.IsVitaminD(m.Name)).Select(m => m.Id).ToList();
        // One deleted since was still given: found by the doses there are, so nobody else's come with it.
        var doses = await db.MedicationDoses.Where(d => d.AdministeredAt >= from && d.AdministeredAt < to).Select(d => d.MedicineId).ToListAsync(context.CancellationToken);
        var names = await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => doses.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, context.CancellationToken);
        var days = Enumerable.Range(0, count).Select(n => today.AddDays(n + 1 - count)).ToList();
        // Medicines lists these among its doses, and must have them for as long as it goes back.
        var start = LocalTimes.StartOf(today.AddDays(1 - Math.Max(count, ways.Get(FeedingSettings.DosesListed))), zone);
        var feeds = await db.FeedingEntries.Where(e => e.VitaminDAdministered && e.DateTime >= start && e.DateTime < to).OrderByDescending(e => e.DateTime).Select(e => new { e.Id, e.DateTime }).ToListAsync(context.CancellationToken);
        return new()
        {
            Days = { days.Select(d => new VitaminDDay { Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Given = given.Contains(d) }) },
            DaysGiven = days.Count(given.Contains),
            // Today isn't over.
            DaysInARow = Enumerable.Reverse(days).Skip(given.Contains(today) ? 0 : 1).TakeWhile(given.Contains).Count(),
            FeedsToday = feeds.Count(f => f.DateTime >= from),
            DosesToday = doses.Count(id => MedicineNames.IsVitaminD(names.GetValueOrDefault(id, ""))),
            MedicineIds = { called.Where(id => theirs.GetValueOrDefault(id) is { Given: true }) }, Feeds = { feeds.Select(f => new VitaminDFeed { FeedId = f.Id, Time = f.DateTime.ToTimestamp() }) }, UnsaidMedicineIds = { called.Where(id => !theirs.ContainsKey(id)) },
        };
    }

    /// <summary>The days it was given, of those from one to another.</summary>
    public static async Task<HashSet<DateOnly>> GivenAsync(FeedingContext db, DateOnly first, DateOnly last, TimeZoneInfo zone, CancellationToken ct)
    {
        var (from, to) = (LocalTimes.StartOf(first, zone), LocalTimes.StartOf(last.AddDays(1), zone));
        var feeds = await db.FeedingEntries.Where(e => e.VitaminDAdministered && e.DateTime >= from && e.DateTime < to).Select(e => e.DateTime).ToListAsync(ct);
        // A medicine deleted since was still given.
        var called = (await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Select(m => new { m.Id, m.Name }).ToListAsync(ct)).Where(m => MedicineNames.IsVitaminD(m.Name)).Select(m => m.Id).ToList();
        var doses = await db.MedicationDoses.Where(d => called.Contains(d.MedicineId) && d.AdministeredAt >= from && d.AdministeredAt < to).Select(d => d.AdministeredAt).ToListAsync(ct);
        return [.. feeds.Concat(doses).Select(at => LocalTimes.DayOf(at, zone))];
    }
}
