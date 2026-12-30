using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Auth;
using Feeding.Models;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Sleep)]
internal sealed class SleepGrpcService(Records records, Turns turns, SleepSessionService sleeps, IDbContextFactory<FeedingContext> contexts) : SleepService.SleepServiceBase
{
    private const string What = "Sleep";

    /// <summary>One never ended isn't under way for ever. The shared services use the same limit.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(24);

    public override async Task<ListSleepsResponse> ListSleeps(ListSleepsRequest request, ServerCallContext context)
    {
        var (from, to) = new Problems().Range(request.From, request.To, records.Now);
        var rows = await records.ListAsync<SleepSession>(s => s.StartTime >= from && s.StartTime < to, s => s.StartTime, request.ShowDeleted, context.CancellationToken);
        return new() { Sleeps = { rows.Select(ToContract) } };
    }

    public override async Task<GetSleepResponse> GetSleep(GetSleepRequest request, ServerCallContext context) =>
        new() { Sleep = ToContract(await records.GetAsync<SleepSession>(request.Id, What, Any, context.CancellationToken, request.ShowDeleted)) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateSleepResponse> CreateSleep(CreateSleepRequest request, ServerCallContext context)
    {
        var sleep = request.Sleep ?? new();
        var problems = new Problems();
        var id = problems.ClientId(sleep.ClientId);
        var start = problems.Time(sleep.StartTime, "start_time", records.Now, required: true);
        var end = End(sleep, start, problems);
        problems.Unless(end is not null, "end_time", "Say when it ended, or start a sleep instead.");
        problems.ThrowIfAny();
        return new() { Sleep = ToContract(await records.MakeOnceAsync(id, What, Any, () => sleeps.AddHistoricalSessionAsync(start, end, id), context.CancellationToken)) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<StartSleepResponse> StartSleep(StartSleepRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        var id = problems.ClientId(request.ClientId);
        var start = problems.Time(request.StartTime, "start_time", records.Now);
        var said = problems.Time(request.SaidTime, "said_time", records.Now);
        problems.ThrowIfAny();
        return new()
        {
            // One at a time, or two started at once would each find none under way.
            Sleep = ToContract(await turns.TakeAsync("sleep", () => records.MakeOnceAsync(id, What, Any, async () =>
            {
                // Checked only if it's new: an old start sent again is still answered. A minute's grace, for the time it took to arrive.
                problems.Unless(start >= said.AddHours(-6).AddMinutes(-1), "start_time", "That's more than six hours ago. Add it with both times instead.");
                problems.Unless(start > records.Now - Longest, "start_time", "That's more than a day ago. Add it with both times instead.");
                problems.ThrowIfAny();
                if (await SinceAsync(start, context.CancellationToken) is { } since)
                {
                    problems.Add("start_time", since.StartTime <= start ? "A sleep at that time is already recorded. If this was another, change that one, or add this with both times." : "A sleep after that is already recorded. If this was another, add it with both times.");
                    problems.ThrowIfAny();
                }

                return await sleeps.StartSleepSessionAsync(start, id, said);
            }, context.CancellationToken), context.CancellationToken)),
        };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<EndSleepResponse> EndSleep(EndSleepRequest request, ServerCallContext context)
    {
        DateTime? replaced = null;
        // In turn with a start, or this could end a sleep after another that's being saved had begun.
        var sleep = ToContract(await turns.TakeAsync("sleep", async () => await records.ChangeAsync<SleepSession>(await WhichAsync(request, context.CancellationToken), What, Any, async (db, s) =>
        {
            if (s.EndTime is { } ended && !(request.EndTime?.ToDateTime() is { } woke && woke > ended && await IsByALateOneAsync(db, s, ended, woke, context.CancellationToken))) return false;
            var now = records.Now;
            if ((request.EndTime?.ToDateTime() ?? now) - s.StartTime > Longest) throw Problems.NotNow("This sleep began more than a day ago. Change it to say when it ended.");
            var end = now < s.StartTime ? s.StartTime : now;
            if (request.EndTime is not null)
            {
                var problems = new Problems();
                end = problems.Time(request.EndTime, "end_time", now);
                problems.Unless(end > s.StartTime, "end_time", "It has to end after it started.");
                problems.ThrowIfAny();
            }

            replaced = s.EndTime;
            SetTimes(s, s.StartTime, end);
            return true;
        }, context.CancellationToken), context.CancellationToken));
        sleep.ReplacedEndTime = replaced?.ToTimestamp();
        return new() { Sleep = sleep };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateSleepResponse> UpdateSleep(UpdateSleepRequest request, ServerCallContext context)
    {
        var sleep = request.Sleep ?? new();
        return new()
        {
            Sleep = ToContract(await records.UpdateAsync<SleepSession>(sleep.Id, sleep.UpdateTime, What, Any, s =>
            {
                var problems = new Problems();
                var start = problems.Time(sleep.StartTime, "start_time", records.Now, required: true);
                var end = End(sleep, start, problems);
                problems.Unless(end is not null || s.EndTime is null, "end_time", "Say when it ended.");
                problems.ThrowIfAny();
                SetTimes(s, start, end);
            }, context.CancellationToken)),
        };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteSleepResponse> DeleteSleep(DeleteSleepRequest request, ServerCallContext context)
    {
        await records.GetAsync<SleepSession>(request.Id, What, Any, context.CancellationToken);
        await sleeps.DeleteSleepSessionAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreSleepResponse> RestoreSleep(RestoreSleepRequest request, ServerCallContext context)
    {
        await records.GetAsync<SleepSession>(request.Id, What, Any, context.CancellationToken, evenDeleted: true);
        await sleeps.RestoreSleepSessionAsync(request.Id);
        return new() { Sleep = ToContract(await records.GetAsync<SleepSession>(request.Id, What, Any, context.CancellationToken)) };
    }

    private async Task<int> WhichAsync(EndSleepRequest request, CancellationToken ct)
    {
        if (request.Id != 0) return request.Id;
        var problems = new Problems();
        var id = problems.ClientId(request.StartClientId);
        var end = problems.Time(request.EndTime, "end_time", records.Now);
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var earliest = end - Longest;
        return id is null ? 0 : await db.SleepSessions.Where(s => s.ClientId == id).Select(s => s.Id).FirstOrDefaultAsync(ct) is > 0 and var mine ? mine
            : await db.SleepSessions.Where(s => s.EndTime == null && s.StartTime < end && s.StartTime >= earliest).OrderByDescending(s => s.StartTime).Select(s => s.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Whether it ended only because a feed or nappy a phone had kept arrived, and no other sleep began before they're said to have woken. That was
    /// a guess, and somebody who was there knows better. One logged as it was had ended it before everybody's eyes, and an end somebody typed is what they said.
    /// </summary>
    private static async Task<bool> IsByALateOneAsync(FeedingContext db, SleepSession s, DateTime ended, DateTime woke, CancellationToken ct)
    {
        // It's recorded in the moment after it ends the sleep, and by then that end is past.
        if (s.UpdatedAt is not { } changed || changed - ended < TimeSpan.FromSeconds(30)) return false;
        var (from, until, had) = (changed, changed.AddSeconds(30), ended.AddMinutes(-6));
        return await db.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(e => e.CreatedAt >= from && e.CreatedAt <= until && e.DateTime >= had && e.DateTime <= ended, ct)
            && !await db.SleepSessions.AnyAsync(o => o.Id != s.Id && o.StartTime >= ended && o.StartTime < woke, ct);
    }

    /// <summary>A sleep that's over, but not before this. Null when one is under way: that one is the answer. To the minute, as times are typed.</summary>
    private async Task<SleepSession?> SinceAsync(DateTime start, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var (earliest, after) = (records.Now - Longest, start.AddMinutes(1));
        return await db.SleepSessions.AnyAsync(s => s.EndTime == null && s.StartTime >= earliest, ct) ? null
            : await db.SleepSessions.AsNoTracking().Where(s => s.EndTime > after).OrderBy(s => s.StartTime).FirstOrDefaultAsync(ct);
    }

    private static bool Any(SleepSession _) => true;

    private DateTime? End(Sleep sleep, DateTime start, Problems problems)
    {
        if (sleep.EndTime is null) return null;
        var end = problems.Time(sleep.EndTime, "end_time", records.Now);
        problems.Unless(sleep.StartTime is null || end > start, "end_time", "It has to end after it started.");
        return end;
    }

    private static void SetTimes(SleepSession s, DateTime start, DateTime? end)
    {
        (s.StartTime, s.EndTime) = (start, end);
        s.DurationMinutes = end is { } at ? (int)(at - start).TotalMinutes : null;
    }

    public static Sleep ToContract(SleepSession s)
    {
        var sleep = new Sleep
        {
            Id = s.Id, StartTime = s.StartTime.ToTimestamp(), EndTime = s.EndTime?.ToTimestamp(),
            UpdateTime = Records.Version(s).ToTimestamp(), ClientId = s.ClientId?.ToString() ?? "", Deleted = s.IsDeleted,
        };
        if (s.EndTime is { } end) sleep.Minutes = s.DurationMinutes ?? (int)(end - s.StartTime).TotalMinutes;
        return sleep;
    }
}
