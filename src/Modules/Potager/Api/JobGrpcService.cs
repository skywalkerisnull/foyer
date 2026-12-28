using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Reads what <see cref="JobRules"/> works from, and keeps the ticks.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class JobGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, INotifier notifier) : JobService.JobServiceBase
{
    public override async Task<ListJobsResponse> ListJobs(ListJobsRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today, context.CancellationToken);
        var beds = await db.Beds.AsNoTracking().OrderBy(b => b.NameKey).ToListAsync(ct);
        var growing = await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null).OrderBy(p => p.ReadyOn).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Plant.Name, p.BedId, Bed = p.Bed!.Name, p.StartedOn, p.ReadyOn, Picked = db.Harvests.Where(h => h.PlantingId == p.Id).Max(h => (DateOnly?)h.PickedOn) }).ToListAsync(ct);
        var plants = await db.Plants.AsNoTracking().Where(p => p.Chosen).OrderBy(p => p.NameKey)
            .Select(p => new { p.Id, p.Name, p.Start, p.SowFrom, p.SowTo, Last = db.Plantings.Where(x => x.PlantId == p.Id).Max(x => (DateOnly?)x.StartedOn) }).ToListAsync(ct);
        var ticked = await db.JobTicks.AsNoTracking().GroupBy(t => new { t.Kind, t.About }).Select(g => new { g.Key.Kind, g.Key.About, On = g.Max(t => t.DoneOn) }).ToListAsync(ct);
        var inBed = growing.ToLookup(p => p.BedId);

        var due = JobRules.Due(
            beds.Select(b => new BedToTend(b.Id, b.Name, [.. inBed[b.Id].Select(p => p.Name).Distinct()], b.WaterEveryDays, b.FeedEveryWeeks,
                b.Kind == (short)BedKind.Tree ? b.AddedOn : inBed[b.Id].Select(p => (DateOnly?)p.StartedOn).Min())),
            plants.Select(p => new PlantToSow(p.Id, p.Name, Whole(p.Start), SowingWindow.Of(p.SowFrom, p.SowTo), p.Last)),
            growing.Select(p => new PlantToPick(p.Id, p.Name, p.Bed, p.ReadyOn, p.Picked)),
            ticked.ToDictionary(t => new JobKey((JobSort)t.Kind, t.About), t => t.On), today);
        var response = new ListJobsResponse { Jobs = { due.Select(j => ToContract(j.Key, j.Title, j.Detail, j.Pressing, j.From)) } };

        foreach (var done in await db.JobTicks.AsNoTracking().Include(t => t.Person).Where(t => t.DoneOn == today).OrderBy(t => t.Kind).ThenBy(t => t.About).ToListAsync(ct))
        {
            if (await TitleAsync(new((JobSort)done.Kind, done.About), ct) is not { } title) continue;
            var job = ToContract(new((JobSort)done.Kind, done.About), title, "", false);
            (job.DoneBy, job.DoneOn) = (done.Person?.Name ?? "", Rpc.Day(done.DoneOn));
            response.DoneToday.Add(job);
        }

        return response;
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<MarkJobDoneResponse> MarkJobDone(MarkJobDoneRequest request, ServerCallContext context)
    {
        var (key, on) = (await FindAsync(request.Id, context.CancellationToken), On(request.DoneOn));
        var who = await gardeners.WhoAsync(context.User(), context.CancellationToken);
        await db.Database.ExecuteSqlAsync($"INSERT INTO potager.job_ticks (kind, about, done_on, done_by) VALUES ({(short)key.Sort}, {key.About}, {on}, {who}) ON CONFLICT DO NOTHING", context.CancellationToken);
        if (key.Sort == JobSort.Harvest) await notifier.WithdrawAsync(PotagerModule.Id, Notifications.ReadyNotices.About(key.About.ToString()), ct: CancellationToken.None);
        return new();
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<UndoJobResponse> UndoJob(UndoJobRequest request, ServerCallContext context)
    {
        var (key, on) = (await FindAsync(request.Id, context.CancellationToken), On(request.DoneOn));
        await db.JobTicks.Where(t => t.Kind == (short)key.Sort && t.About == key.About && t.DoneOn == on).ExecuteDeleteAsync(context.CancellationToken);
        return new();
    }

    private DateOnly On(string said)
    {
        var problems = new Problems();
        var on = problems.Day(said, "done_on") ?? clock.Today;
        problems.Check(on <= clock.Today, "done_on", "That day hasn't come yet.");
        problems.Throw();
        return on;
    }

    private async Task<JobKey> FindAsync(string id, CancellationToken ct) =>
        JobKey.Parse(id) is { } key && await TitleAsync(key, ct) is not null ? key : throw Rpc.NotFound("Job");

    /// <summary>What a job is called once it's done; null when what it was about has gone.</summary>
    private async Task<string?> TitleAsync(JobKey key, CancellationToken ct) => key.Sort switch
    {
        JobSort.Water => await db.Beds.Where(b => b.Id == key.About).Select(b => b.Name).FirstOrDefaultAsync(ct) is { } bed ? "Water " + bed : null,
        JobSort.Feed => await db.Beds.Where(b => b.Id == key.About).Select(b => b.Name).FirstOrDefaultAsync(ct) is { } bed ? "Feed " + bed : null,
        JobSort.Sow => await db.Plants.Where(p => p.Id == key.About).Select(p => new { p.Name, p.Start }).FirstOrDefaultAsync(ct) is { } plant ? JobRules.SowTitle(plant.Name, Whole(plant.Start)) : null,
        _ => await db.Plantings.Where(p => p.Id == key.About).Select(p => p.Plant.Name).FirstOrDefaultAsync(ct) is { } picked ? "Pick " + JobRules.Name(picked) : null,
    };

    /// <summary>Planted rather than sown.</summary>
    private static bool Whole(short start) => start is (short)Start.Cutting or (short)Start.Seedling;

    private static Job ToContract(JobKey key, string title, string detail, bool pressing, DateOnly? from = null) =>
        new() { Id = key.ToString(), Kind = (JobKind)key.Sort, Title = title, Detail = detail, AboutId = key.About.ToString(), Pressing = pressing, DueFrom = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "" };
}
