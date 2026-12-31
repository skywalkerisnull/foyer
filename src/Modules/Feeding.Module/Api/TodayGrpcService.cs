using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NoFeature("Of all of them: it leaves out what's off, and says so.")]
internal sealed class TodayGrpcService(Records records, MedicationService medicines, IFeatures features, IDbContextFactory<FeedingContext> contexts) : TodayService.TodayServiceBase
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
        var newest = db.FeedingEntries.AsNoTracking().OrderByDescending(e => e.DateTime).ThenByDescending(e => e.Id);
        var lastFeed = await newest.FirstOrDefaultAsync(e => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null, ct);
        var lastNappy = await newest.FirstOrDefaultAsync(e => e.WetNappies != null || e.DirtyNappies != null, ct);
        var recent = now - SleepGrpcService.Longest;
        var asleep = await db.SleepSessions.AsNoTracking().Where(s => s.EndTime == null && s.StartTime >= recent).OrderByDescending(s => s.StartTime).FirstOrDefaultAsync(ct);
        // On the day it was over, as on the Sleep page and the charts: a night is the morning's. Over a day long, one of its times is wrong, so it isn't counted.
        var sleeps = (await db.SleepSessions.AsNoTracking().Where(s => s.EndTime >= from && s.EndTime < to).ToListAsync(ct)).Where(s => s.EndTime - s.StartTime <= SleepGrpcService.Longest).ToList();
        if (asleep is not null) sleeps.Add(asleep);
        var woke = asleep is null ? await db.SleepSessions.MaxAsync(s => s.EndTime, ct) : null;

        var feeds = entries.Where(FeedGrpcService.IsFeed).ToList();
        var nappies = entries.Where(NappyGrpcService.IsNappy).ToList();
        var used = features.Here();
        var (feeding, changing, sleeping) = (used[Switches.Feeds], used[Switches.Nappies], used[Switches.Sleep]);
        var answer = new GetTodayResponse
        {
            Date = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            TurnedOff = { used.Off(Switches.All.Select(f => f.Id)) },
        };
        if (feeding)
        {
            answer.LastFeed = lastFeed is null ? null : (await FeedGrpcService.NamedAsync(db, [FeedGrpcService.ToContract(lastFeed)], ct))[0];
            answer.Feeds = feeds.Count;
            answer.BreastMinutes = feeds.Where(e => e.IsBF).Sum(e => e.BFDurationMinutes ?? 0);
            answer.EbmMl = feeds.Sum(e => Amounts.Read(e.AmountEBM).Ml ?? 0);
            answer.FormulaMl = feeds.Sum(e => Amounts.Read(e.AmountFormula).Ml ?? 0);
            answer.OtherMilkMl = feeds.Sum(e => e.OtherMilkMl ?? 0);
            answer.UnmeasuredFeeds = feeds.Count(e => e.IsEBM && Amounts.Read(e.AmountEBM).Ml is null || e.IsIF && Amounts.Read(e.AmountFormula).Ml is null || e.OtherMilkFoodId != null && e.OtherMilkMl is null);
        }

        if (changing)
        {
            answer.LastNappy = lastNappy is null ? null : NappyGrpcService.ToContract(lastNappy);
            answer.Nappies = nappies.Count;
            answer.Wet = nappies.Count(e => e.WetNappies is not null);
            answer.Dirty = nappies.Count(e => e.DirtyNappies is not null);
        }

        if (sleeping)
        {
            answer.CurrentSleep = asleep is null ? null : SleepGrpcService.ToContract(asleep);
            answer.AwakeSince = woke?.ToTimestamp();
            answer.Sleeps = sleeps.Count;
            // By its times, as everywhere: the length kept beside them has been wrong.
            answer.SleepMinutes = sleeps.Sum(s => Math.Max(0, (int)((s.EndTime ?? now) - s.StartTime).TotalMinutes));
        }

        if (used[Switches.VitaminD]) answer.VitaminD = (await VitaminDGrpcService.GivenAsync(db, day, day, zone, ct)).Count > 0;
        if (used[Switches.Medicines]) answer.Medicines.Add((await medicines.GetActiveStatusesAsync()).Select(MedicineGrpcService.ToContract));
        return answer;
    }
}
