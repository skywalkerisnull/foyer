using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class TodayGrpcService(Records records, MedicationService medicines, IDbContextFactory<FeedingContext> contexts) : TodayService.TodayServiceBase
{
    public override async Task<GetTodayResponse> GetToday(GetTodayRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        problems.Unless(LocalTimes.TryZone(request.TimeZone, out var zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        problems.ThrowIfAny();

        var ct = context.CancellationToken;
        var now = records.Now;
        var day = LocalTimes.DayOf(now, zone);
        var (from, to) = (LocalTimes.StartOf(day, zone), LocalTimes.StartOf(day.AddDays(1), zone));

        await using var db = await contexts.CreateDbContextAsync(ct);
        var entries = await db.FeedingEntries.AsNoTracking().Where(e => e.DateTime >= from && e.DateTime < to).ToListAsync(ct);
        // On the day it began, as today's app has it here. Over a day long, one of its times is wrong, so it isn't counted.
        var sleeps = (await db.SleepSessions.AsNoTracking().Where(s => s.StartTime >= from && s.StartTime < to).ToListAsync(ct)).Where(s => s.EndTime is null || s.EndTime - s.StartTime <= SleepGrpcService.Longest).ToList();
        var newest = db.FeedingEntries.AsNoTracking().OrderByDescending(e => e.DateTime).ThenByDescending(e => e.Id);
        var lastFeed = await newest.FirstOrDefaultAsync(e => e.IsBF || e.IsEBM || e.IsIF, ct);
        var lastNappy = await newest.FirstOrDefaultAsync(e => e.WetNappies != null || e.DirtyNappies != null, ct);
        var recent = now - SleepGrpcService.Longest;
        var asleep = await db.SleepSessions.AsNoTracking().Where(s => s.EndTime == null && s.StartTime >= recent).OrderByDescending(s => s.StartTime).FirstOrDefaultAsync(ct);
        var woke = asleep is null ? await db.SleepSessions.MaxAsync(s => s.EndTime, ct) : null;

        var feeds = entries.Where(FeedGrpcService.IsFeed).ToList();
        var nappies = entries.Where(NappyGrpcService.IsNappy).ToList();
        return new()
        {
            Date = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            LastFeed = lastFeed is null ? null : FeedGrpcService.ToContract(lastFeed),
            LastNappy = lastNappy is null ? null : NappyGrpcService.ToContract(lastNappy),
            CurrentSleep = asleep is null ? null : SleepGrpcService.ToContract(asleep),
            AwakeSince = woke?.ToTimestamp(),
            Feeds = feeds.Count,
            BreastMinutes = feeds.Where(e => e.IsBF).Sum(e => e.BFDurationMinutes ?? 0),
            EbmMl = feeds.Sum(e => Amounts.Read(e.AmountEBM).Ml ?? 0),
            FormulaMl = feeds.Sum(e => Amounts.Read(e.AmountFormula).Ml ?? 0),
            VitaminD = (await VitaminDGrpcService.GivenAsync(db, day, day, zone, ct)).Count > 0,
            Nappies = nappies.Count,
            Wet = nappies.Count(e => e.WetNappies is not null),
            Dirty = nappies.Count(e => e.DirtyNappies is not null),
            Sleeps = sleeps.Count,
            // By its times, as everywhere: the length kept beside them has been wrong. One never ended counts only while it's the one under way.
            SleepMinutes = sleeps.Sum(s => s.EndTime is null && s.Id != asleep?.Id ? 0 : Math.Max(0, (int)((s.EndTime ?? now) - s.StartTime).TotalMinutes)),
            Medicines = { (await medicines.GetActiveStatusesAsync()).Select(s => MedicineGrpcService.ToContract(s.Medicine, s)) },
        };
    }
}
