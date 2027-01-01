using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>The jobs there are today, and their ticks.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class JobGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, Boxes boxes, INotifier notifier, GardenConditions conditions, Frosts frosts, Supports supports, Sprayings sprayings, IFeatures features, Chores chores) : JobService.JobServiceBase
{
    public override async Task<ListJobsResponse> ListJobs(ListJobsRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today, context.CancellationToken);
        var due = await TodaysJobs.DueAsync(db, await boxes.NowAsync(ct), conditions, clock, sprayings, ct);
        var response = new ListJobsResponse { Jobs = { due.Select(j => ToContract(j.Key, j.Title, j.Detail, j.Pressing, j.From, j.WorseFrom, j.SeenFrom, j.CheckLabel)) } };
        // After what won't wait.
        var (at, mine) = (due.Count(j => j.Pressing), await ChoresAsync(today, ct));
        foreach (var job in mine) response.Jobs.Insert(at++, job);
        response.KeepOff.AddRange((await sprayings.KeepOffAsync(ct)).Values.Select(o => o.Says));
        Guid[] picks = [.. due.Where(j => j.Key.Sort == JobSort.Harvest).Select(j => j.Key.About)];
        if (picks.Length > 0)
        {
            var beds = await db.Plantings.AsNoTracking().Where(p => picks.Contains(p.Id)).ToDictionaryAsync(p => p.Id.ToString(), p => p.BedId, ct);
            foreach (var job in response.Jobs.Where(j => j.Kind == JobKind.Harvest)) job.BedId = beds.GetValueOrDefault(job.AboutId)?.ToString() ?? "";
        }

        if (await frosts.TonightAsync(ct) is { } frost) response.Frost = frosts.ToContract(frost);
        response.Wind = await supports.WindAsync(ct);
        var (may, who) = (context.User().May(PotagerPolicies.Jobs), await gardeners.WhoAsync(context.User(), ct));
        var everyone = await gardeners.EveryoneAsync(ct);
        var since = GardenClock.At(today, TimeOnly.MinValue, clock.Zone);
        if (features.On(Switches.Wicking)) foreach (var fill in (await db.Fills.AsNoTracking().Include(f => f.Bed).Where(f => f.FilledAt >= since && !f.OnlyLooked).OrderBy(f => f.FilledAt).ToListAsync(ct)).GroupBy(f => f.BedId).Select(g => g.Last()))
        {
            var job = ToContract(new(JobSort.Fill, fill.BedId), "Fill " + fill.Bed!.Name, "", false);
            (job.DoneBy, job.DoneOn, job.MayUndo) = (everyone.Find(fill.FilledBy)?.Name ?? "", Rpc.Day(today), may && Boxes.May(fill, who, context.User().May(PotagerPolicies.Plan)));
            response.DoneToday.Add(job);
        }

        foreach (var done in await db.JobTicks.AsNoTracking().Where(t => t.DoneOn == today).OrderBy(t => t.Kind).ThenBy(t => t.About).ToListAsync(ct))
        {
            if (await TitleAsync(new((JobSort)done.Kind, done.About), ct) is not { } title) continue;
            var job = ToContract(new((JobSort)done.Kind, done.About), title, "", false);
            (job.DoneBy, job.DoneOn, job.MayUndo) = (everyone.Find(done.DoneBy)?.Name ?? "", Rpc.Day(done.DoneOn), may);
            response.DoneToday.Add(job);
        }

        var plan = context.User().May(PotagerPolicies.Plan);
        foreach (var r in await db.ChoreRecords.AsNoTracking().Where(r => r.ChoreId != null && !r.Skipped && (r.DoneOn == today || r.WateredOn == today)).OrderBy(r => r.RecordedAt).ToListAsync(ct))
        {
            if (r.DoneOn == today)
            {
                var job = ToContract(new(JobSort.Chore, r.ChoreId!.Value), r.Title, "", false);
                (job.ChoreKind, job.DoneBy, job.DoneOn, job.MayUndo) = ((ChoreKind)r.Kind, r.Who.Length > 0 ? r.Who : everyone.Find(r.PersonId)?.Name ?? "", Rpc.Day(today), may && r.SprayId is null && (plan || (who is not null && r.RecordedBy == who)));
                response.DoneToday.Add(job);
            }

            if (r.WateredOn != today) continue;
            var water = ToContract(new(JobSort.WaterIn, r.Id), WaterIn(r), "", false);
            (water.DoneOn, water.MayUndo) = (Rpc.Day(today), may);
            response.DoneToday.Add(water);
        }

        return response;
    }

    /// <summary>How long it's worth saying that something's to be watered in.</summary>
    private const int WaterInDays = 7;

    private static string WaterIn(ChoreRecordEntity r) => $"Water it in: {r.Title}";

    /// <summary>The home's own that are for today or before, and what was put down that's waiting for water.</summary>
    private async Task<IReadOnlyList<Job>> ChoresAsync(DateOnly today, CancellationToken ct)
    {
        List<Job> jobs = [];
        foreach (var r in await db.ChoreRecords.AsNoTracking().Where(r => r.WaterIn && r.WateredOn == null && r.DoneOn > today.AddDays(-WaterInDays)).OrderBy(r => r.DoneOn).ThenBy(r => r.RecordedAt).ToListAsync(ct))
            jobs.Add(ToContract(new(JobSort.WaterIn, r.Id), WaterIn(r), $"{(r.Product.Length > 0 ? r.Product : "What went on")} says to be watered in. Done {JobRules.Day(r.DoneOn, today)}", false, r.DoneOn));
        var everyone = await gardeners.EveryoneAsync(ct);
        foreach (var c in (await chores.NowAsync(ct)).All.Where(c => c.Offer.On <= today))
        {
            var asks = c.DidItHappen(today);
            var job = ToContract(new(JobSort.Chore, c.Its.Id), c.Title, string.Join(". ", new[] { everyone.Find(c.Its.PersonId)?.Name ?? "", asks ? $"Booked for {JobRules.Day(c.Due.Due!.Value, today)}. Did it happen?" : c.Due.Booked ? Booked(c.Its) : c.Offer.Says.Length > 0 ? c.Offer.Says.TrimEnd('.') : Due(c, today), c.KeepOff.TrimEnd('.') }.Where(t => t.Length > 0)), false, c.Offer.On);
            (job.ChoreKind, job.DidItHappen) = (c.Kind, asks);
            jobs.Add(job);
        }

        return jobs;
    }

    private static string Due(ChoreNow c, DateOnly today) => (c.Due.Due < today ? $"Was due {JobRules.Day(c.Due.Due.Value, today)}" : "Due today") + (c.Done is { } done ? $". Last {ChoreRules.Done(c.Kind)} {JobRules.Day(done.DoneOn, today)}" : "");

    /// <summary>"Booked for today, 9 am to 11 am, with Green Edges".</summary>
    private static string Booked(ChoreEntity c)
    {
        static string Clock(TimeOnly at) => SprayRules.Clock(new(new DateOnly(2000, 1, 1).ToDateTime(at), TimeSpan.Zero));
        return "Booked for today" + (c.BookedFrom is { } from ? $", {(c.BookedTo is null ? "from " : "")}{Clock(from)}{(c.BookedTo is { } to ? " to " + Clock(to) : "")}" : "") + (c.BookedWho.Length > 0 ? $", with {c.BookedWho}" : "");
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<MarkJobDoneResponse> MarkJobDone(MarkJobDoneRequest request, ServerCallContext context)
    {
        var (key, on) = (await FindAsync(request.Id, context.CancellationToken), On(request.DoneOn));
        var who = await gardeners.WhoAsync(context.User(), context.CancellationToken);
        // Left alone this time, which is for whoever sprays to say. Done, it's recorded, with its days before picking.
        if (key.Sort == JobSort.SprayAgain && !context.User().May(PotagerPolicies.Spray)) throw new RpcException(new(StatusCode.PermissionDenied, "Whoever looks after spraying says that."));
        if (key.Sort == JobSort.Fill)
        {
            await boxes.FillAsync(key.About, Found.Unspecified, null, Guid.CreateVersion7(), who, context.CancellationToken, on);
            return new();
        }

        if (key.Sort == JobSort.FirstFill)
        {
            // Each is a fill of its own, and is taken back by itself. Pressed twice, there are none left.
            foreach (var bed in await db.Beds.Where(b => b.ReservoirLitres != null && !db.Fills.Any(f => f.BedId == b.Id)).OrderBy(b => b.NameKey).Select(b => b.Id).ToListAsync(context.CancellationToken))
                await boxes.FillAsync(bed, Found.Unspecified, null, Guid.CreateVersion7(), who, context.CancellationToken, on);
            return new();
        }

        if (key.Sort == JobSort.WaterIn)
        {
            await db.ChoreRecords.Where(r => r.Id == key.About && r.WateredOn == null).ExecuteUpdateAsync(u => u.SetProperty(r => r.WateredOn, on), context.CancellationToken);
            return new();
        }

        if (key.Sort == JobSort.Chore)
        {
            await using var held = await db.Database.BeginTransactionAsync(context.CancellationToken);
            var chore = await chores.HeldAsync(key.About.ToString(), context.CancellationToken);
            if (chore.Kind == (short)ChoreKind.Spray) Problems.Throw("id", "Record what you sprayed instead. That finishes it.");
            var booked = (await chores.OneAsync(chore.Id, context.CancellationToken))?.Due.Booked == true;
            if (await chores.RecordAsync(chore, on, skipped: false, who, context.CancellationToken) is not { } record) return new();
            (record.Product, record.Who) = (chore.Product, booked ? chore.BookedWho : "");
            record.PersonId = record.Who.Length > 0 ? null : who;
            await db.SaveChangesAsync(context.CancellationToken);
            await held.CommitAsync(context.CancellationToken);
            await chores.WithdrawAsync(chore.Id);
            return new();
        }

        await db.InsertMissingAsync(new JobTickEntity { Kind = (short)key.Sort, About = key.About, DoneOn = on, DoneBy = who }, context.CancellationToken);
        if (key.Sort == JobSort.Harvest) await notifier.WithdrawAsync(PotagerModule.Id, Notifications.ReadyNotices.About(key.About.ToString()), ct: CancellationToken.None);
        return new();
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<UndoJobResponse> UndoJob(UndoJobRequest request, ServerCallContext context)
    {
        var (key, on) = (await FindAsync(request.Id, context.CancellationToken), On(request.DoneOn));
        if (key.Sort == JobSort.Fill)
        {
            var (from, to) = (GardenClock.At(on, TimeOnly.MinValue, clock.Zone), GardenClock.At(on.AddDays(1), TimeOnly.MinValue, clock.Zone));
            // Taken back already is what was wanted.
            if (await db.Fills.Where(f => f.BedId == key.About && !f.OnlyLooked && f.FilledAt >= from && f.FilledAt < to).OrderByDescending(f => f.FilledAt).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(context.CancellationToken) is { } fill
                && !await boxes.RemoveAsync(fill, await gardeners.WhoAsync(context.User(), context.CancellationToken), context.User().May(PotagerPolicies.Plan), context.CancellationToken)) throw new RpcException(new(StatusCode.PermissionDenied, "Someone else filled it."));
            return new();
        }

        if (key.Sort == JobSort.FirstFill) return new();
        if (key.Sort == JobSort.WaterIn)
        {
            await db.ChoreRecords.Where(r => r.Id == key.About && r.WateredOn == on).ExecuteUpdateAsync(u => u.SetProperty(r => r.WateredOn, (DateOnly?)null), context.CancellationToken);
            return new();
        }

        if (key.Sort == JobSort.Chore)
        {
            var me = await gardeners.WhoAsync(context.User(), context.CancellationToken);
            var done = await db.ChoreRecords.AsNoTracking().FirstOrDefaultAsync(r => r.ChoreId == key.About && r.DoneOn == on && !r.Skipped, context.CancellationToken);
            if (done is null) return new();
            if (done.SprayId is not null) Problems.Throw("id", "It goes with the spray. Remove that in the diary.");
            if (!context.User().May(PotagerPolicies.Plan) && (me is null || done.RecordedBy != me)) throw new RpcException(new(StatusCode.PermissionDenied, "Someone else did it."));
            await db.ChoreRecords.Where(r => r.Id == done.Id).ExecuteDeleteAsync(context.CancellationToken);
            return new();
        }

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
        JobKey.Parse(id) is not { } key || await TitleAsync(key, ct) is null ? throw Rpc.NotFound("Job")
        : key.Sort is JobSort.Fill or JobSort.FirstFill && !features.On(Switches.Wicking) ? throw Rpc.Off(Switches.Wicking) : key;

    /// <summary>What a job is called once it's done; null when what it was about has gone.</summary>
    private async Task<string?> TitleAsync(JobKey key, CancellationToken ct) => key.Sort switch
    {
        JobSort.Water => await db.Beds.Where(b => b.Id == key.About).Select(b => b.Name).FirstOrDefaultAsync(ct) is { } bed ? "Water " + bed : null,
        JobSort.Feed => await db.Beds.Where(b => b.Id == key.About).Select(b => b.Name).FirstOrDefaultAsync(ct) is { } bed ? "Feed " + bed : null,
        JobSort.Fill => await db.Beds.Where(b => b.Id == key.About && b.ReservoirLitres != null).Select(b => b.Name).FirstOrDefaultAsync(ct) is { } box ? "Fill " + box : null,
        JobSort.FirstFill => await db.Beds.AnyAsync(b => b.Id == key.About && b.ReservoirLitres != null, ct) ? "Say when you filled your wicking boxes" : null,
        JobSort.SprayAgain => await db.Sprays.Where(s => s.Id == key.About).Select(s => s.Product.Name).FirstOrDefaultAsync(ct) is { } product ? "Spray again: " + product : null,
        JobSort.Chore => await db.Chores.Where(c => c.Id == key.About).Select(c => c.Name).FirstOrDefaultAsync(ct),
        JobSort.WaterIn => await db.ChoreRecords.Where(r => r.Id == key.About && r.WaterIn).Select(r => r.Title).FirstOrDefaultAsync(ct),
        JobSort.Sow => await db.Plants.Where(p => p.Id == key.About).Select(p => new { p.Name, p.Start }).FirstOrDefaultAsync(ct) is { } plant ? JobRules.SowTitle(plant.Name, TodaysJobs.Whole(plant.Start)) : null,
        _ => await db.Plantings.Where(p => p.Id == key.About).Select(p => p.Plant.Name).FirstOrDefaultAsync(ct) is { } picked ? "Pick " + JobRules.Name(picked) : null,
    };

    private static Job ToContract(JobKey key, string title, string detail, bool pressing, DateOnly? from = null, DateTimeOffset? worse = null, DateTimeOffset? seen = null, bool check = false) =>
        new() { Id = key.ToString(), Kind = (JobKind)key.Sort, Title = title, Detail = detail, AboutId = key.About.ToString(), Pressing = pressing, DueFrom = from.Day(), WorseFrom = Moment(worse), SeenFrom = Moment(seen), CheckLabel = check };

    private static string Moment(DateTimeOffset? at) => at?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "";
}
