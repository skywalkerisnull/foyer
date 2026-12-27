using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class VitaminDGrpcService(Records records, IDbContextFactory<FeedingContext> contexts) : VitaminDService.VitaminDServiceBase
{
    private const int Days = 30;

    public override async Task<GetVitaminDResponse> GetVitaminD(GetVitaminDRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        problems.Unless(LocalTimes.TryZone(request.TimeZone, out var zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        problems.ThrowIfAny();

        var today = LocalTimes.DayOf(records.Now, zone);
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var given = await GivenAsync(db, today.AddDays(1 - Days), today, zone, context.CancellationToken);
        var days = Enumerable.Range(0, Days).Select(n => today.AddDays(n + 1 - Days)).ToList();
        return new()
        {
            Days = { days.Select(d => new VitaminDDay { Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Given = given.Contains(d) }) },
            DaysGiven = days.Count(given.Contains),
            // Today isn't over.
            DaysInARow = Enumerable.Reverse(days).Skip(given.Contains(today) ? 0 : 1).TakeWhile(given.Contains).Count(),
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
