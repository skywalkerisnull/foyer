using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Upkeep;

[Authorize(Policy = Policies.Member)]
public sealed class UpkeepGrpcService(TablinumDbContext db, HomeClock clock, Household household, INotifier notifier, ISettings settings) : UpkeepService.UpkeepServiceBase
{
    private int Early => settings.Get(TablinumSettings.EarlyCounts);

    public override async Task<GetOverviewResponse> GetOverview(GetOverviewRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var today = clock.Today;
        var me = await household.MeAsync(User(context), ct);
        var jobs = await JobsAsync(db.Jobs.Where(j => j.PersonId == null || (me != null && j.PersonId == me.Id)), context);
        var soon = today.AddDays(settings.Get(TablinumSettings.WarrantyNotice));
        var ending = await db.Things.AsNoTracking().Where(t => t.WarrantyUntil >= today && t.WarrantyUntil <= soon).OrderBy(t => t.WarrantyUntil).ThenBy(t => t.Name).ToListAsync(ct);
        var short_ = await ShortagesAsync(db, ct);
        var buy = today.AddDays(settings.Get(TablinumSettings.BuyNotice));
        return new GetOverviewResponse
        {
            Today = today.Iso(),
            Due = { jobs.Where(j => string.CompareOrdinal(j.NextDue, today.Iso()) <= 0) },
            Next = jobs.FirstOrDefault(j => string.CompareOrdinal(j.NextDue, today.Iso()) > 0),
            WarrantiesEnding = { ending.Select(t => new WarrantyEnding { ThingId = t.Id.ToString(), ThingName = t.Name, Until = t.WarrantyUntil.Iso() }) },
            ToBuy = { short_.Where(s => s.Short.By <= buy).OrderBy(s => s.Short.By).ThenBy(s => s.Of.Name).Select(s => new ToBuy { ConsumableId = s.Of.Id.ToString(), Name = s.Of.Name, Size = s.Of.Size, ShortBy = s.Short.ShortBy, NeededBy = s.Short.By.Iso(), NeededFor = s.Short.For }) },
            Things = await db.Things.CountAsync(ct),
            Jobs = await db.Jobs.CountAsync(ct),
        };
    }

    public override async Task<ListJobsResponse> ListJobs(ListJobsRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var (from, to) = (check.Date("dueFrom", request.DueFrom), check.Date("dueTo", request.DueTo));
        var thing = check.Id("thingId", request.ThingId, "There's no such thing.");
        check.Done();
        return new ListJobsResponse { Jobs = { await JobsAsync(db.Jobs.Where(j => (thing == null || j.ThingId == thing) && (from == null || j.NextDue >= from) && (to == null || j.NextDue <= to)), context) } };
    }

    public override async Task<GetJobResponse> GetJob(GetJobRequest request, ServerCallContext context) => new() { Job = await OneAsync(Checks.Known(request.Id, "Job"), context) };

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<CreateJobResponse> CreateJob(CreateJobRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var said = request.Job ?? new Job();
        var job = new JobEntity { Id = Guid.CreateVersion7(), CreatedAt = clock.Now, UpdatedAt = clock.Now };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var there = Guid.TryParse(said.ThingId, out var thing) && await db.HoldThingAsync(thing, ct);
        var (check, due) = await ApplyAsync(job, said, ct);
        if (there) job.ThingId = thing;
        else check.Wrong("thingId", "Choose a thing.");
        check.Done();
        (job.NextDue, job.DueBy) = (due ?? UpkeepDates.First(job.Rhythm, null, clock.Today, Early), due is null ? DueBy.Schedule : DueBy.Person);
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        var answer = new CreateJobResponse { Job = await OneAsync(job.Id, context) };
        await transaction.CommitAsync(ct);
        return answer;
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<UpdateJobResponse> UpdateJob(UpdateJobRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockAsync(request.Job?.Id, ct);
        Checks.Unchanged(request.Job!.Revision, job.Revision);
        await HoldConsumablesAsync(ct);
        await db.Entry(job).Collection(j => j.Uses).LoadAsync(ct);
        var (rhythm, was) = (job.Rhythm, job.NextDue);
        var (check, due) = await ApplyAsync(job, request.Job, ct);
        check.Done();
        if (due is not { } said || (said == was && job.Rhythm != rhythm)) (job.NextDue, job.DueBy) = (UpkeepDates.First(job.Rhythm, job.LastDone, clock.Today, Early), DueBy.Schedule);
        else if (said != was) (job.NextDue, job.DueBy) = (said, DueBy.Person);
        job.UpdatedAt = clock.Now;
        job.Revision++;
        await db.SaveChangesAsync(ct);
        var answer = new UpdateJobResponse { Job = await OneAsync(job.Id, context) };
        await transaction.CommitAsync(ct);
        if (job.NextDue != was) await WithdrawAsync(job.Id);
        return answer;
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<DeleteJobResponse> DeleteJob(DeleteJobRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockAsync(request.Id, ct);
        await HoldTradesAsync(job.Id, ct);
        await db.Jobs.Where(j => j.Id == job.Id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        await WithdrawAsync(job.Id);
        return new DeleteJobResponse();
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<FinishJobResponse> FinishJob(FinishJobRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockAsync(request.Id, ct);
        // Two people, or two taps: the second finds it done.
        if (request.Round.Length == 0) throw Checks.Invalid("round", "Send the job's round, so it isn't finished twice.");
        if (request.Round != job.Round.ToString(CultureInfo.InvariantCulture)) throw Checks.Invalid("round", "Somebody has already said this is done.");
        var said = new Work { What = job.Name, DoneOn = request.DoneOn, PersonId = request.PersonId, TradeId = request.TradeId, Note = request.Note, CostCents = request.CostCents };
        var work = await RecordAsync(said, Guid.CreateVersion7(), job.ThingId, context, ct);
        (work.JobId, work.DueBefore, work.DueByBefore, work.DoneBefore) = (job.Id, job.NextDue, job.DueBy, job.LastDone);
        (job.NextDue, job.LastDone, job.DueBy) = UpkeepDates.Finish(job.Rhythm, new(job.NextDue, job.LastDone, job.DueBy), work.DoneOn, Early);
        work.DueAfter = job.NextDue;
        job.Revision++;
        job.Round++;
        foreach (var use in await db.JobUses.Where(u => u.JobId == job.Id).OrderBy(u => u.ConsumableId).ToListAsync(ct))
        {
            if (await LockConsumableAsync(use.ConsumableId, ct) is not { } one) continue;
            var took = Math.Min(one.Remaining, use.Amount);
            if (took == 0) continue;
            one.Remaining -= took;
            one.Revision++;
            work.Uses.Add(new WorkUseEntity { ConsumableId = one.Id, Amount = took });
        }

        await db.SaveChangesAsync(ct);
        // Before its thing is let go: somebody may be waiting to delete it.
        var answer = new FinishJobResponse { Job = await OneAsync(job.Id, context), Work = await WorkAsync(work, context) };
        await transaction.CommitAsync(ct);
        await WithdrawAsync(job.Id);
        return answer;
    }

    /// <summary>Takes what people were told of it off their lists. It's saved by now, so whoever asked may have gone.</summary>
    private Task WithdrawAsync(Guid job) => notifier.WithdrawAsync(TablinumModule.Id, Reminders.About(job.ToString()), ct: CancellationToken.None);

    public override async Task<ListWorkResponse> ListWork(ListWorkRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var (thing, job, trade) = (check.Id("thingId", request.ThingId, "There's no such thing."), check.Id("jobId", request.JobId, "There's no such job."), check.Id("tradeId", request.TradeId, "There's no such trade."));
        var limit = check.Number("limit", request.Limit, 0, 200) is 0 ? settings.Get(TablinumSettings.WorkPage, Whom.Platform) : request.Limit;
        check.Done();
        var work = await db.Work.AsNoTracking().Include(w => w.Thing).Where(w => (thing == null || w.ThingId == thing) && (job == null || w.JobId == job) && (trade == null || w.TradeId == trade))
            .OrderByDescending(w => w.DoneOn).ThenByDescending(w => w.RecordedAt).Take(limit).ToListAsync(context.CancellationToken);
        var me = await household.MeAsync(User(context), context.CancellationToken);
        return new ListWorkResponse { Work = { work.Select(w => ToContract(w, me, context)) } };
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<RecordWorkResponse> RecordWork(RecordWorkRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var said = request.Work ?? new Work();
        var id = Checks.Own("id", said.Id);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.InTurnAsync(id, ct);
        var thing = Guid.TryParse(said.ThingId, out var known) && await db.HoldThingAsync(known, ct) ? known : throw Checks.Invalid("thingId", "Choose a thing.");
        var there = await db.Work.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct);
        var work = await RecordAsync(said, id, thing, context, ct);
        if (there is not null)
        {
            // Sent twice: it's been recorded, as this.
            if ((there.ThingId, there.JobId, there.RecordedBy, there.What, there.DoneOn, there.PersonId, there.TradeId, there.Note, there.CostCents) != (thing, null, work.RecordedBy, work.What, work.DoneOn, work.PersonId, work.TradeId, work.Note, work.CostCents)) throw Checks.Invalid("id", Checks.Saved);
            db.ChangeTracker.Clear();
            return new RecordWorkResponse { Work = await WorkAsync(await db.Work.FirstAsync(w => w.Id == id, ct), context) };
        }

        await db.SaveChangesAsync(ct);
        var answer = new RecordWorkResponse { Work = await WorkAsync(work, context) };
        await transaction.CommitAsync(ct);
        return answer;
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<DeleteWorkResponse> DeleteWork(DeleteWorkRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = Checks.Known(request.Id, "Record");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The thing and the job first, as finishing does, so the two never wait for each other.
        var of = await db.Work.Where(w => w.Id == id).Select(w => new { w.ThingId, w.JobId }).FirstOrDefaultAsync(ct);
        if (of is null || !await db.HoldThingAsync(of.ThingId, ct)) throw Checks.NotFound("Record");
        var job = of.JobId is null ? null : await db.Jobs.FromSql($"SELECT * FROM tablinum.jobs WHERE id = {of.JobId} FOR UPDATE").FirstOrDefaultAsync(ct);
        if (job is not null) await HoldTradesAsync(job.Id, ct);
        var work = await db.Work.FromSql($"SELECT * FROM tablinum.work WHERE id = {id} FOR UPDATE").AsNoTracking().Include(w => w.Uses).FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Record");
        if (!MayUndo(work, await household.MeAsync(User(context), ct), context)) throw Checks.NotYours();
        foreach (var use in work.Uses.OrderBy(u => u.ConsumableId))
        {
            if (await LockConsumableAsync(use.ConsumableId, ct) is not { } one) continue;
            one.Remaining = Math.Min(ConsumableGrpcService.Most, one.Remaining + use.Amount);
            one.Revision++;
        }

        if (job is not null)
        {
            var all = await db.Work.Where(w => w.JobId == job.Id).OrderBy(w => w.RecordedAt).ThenBy(w => w.Id).ToListAsync(ct);
            var (rest, now) = UpkeepDates.Without(job.Rhythm, [.. all.Select(w => new Finished(w.Id, w.DoneOn, new(w.DueBefore!.Value, w.DoneBefore, w.DueByBefore), w.DueAfter!.Value))], id, new(job.NextDue, job.LastDone, job.DueBy), Early);
            foreach (var stays in rest)
            {
                var record = all.Single(w => w.Id == stays.Id);
                (record.DueBefore, record.DoneBefore, record.DueByBefore, record.DueAfter) = (stays.Before.Due, stays.Before.Done, stays.Before.By, stays.DueAfter);
            }

            (job.NextDue, job.LastDone, job.DueBy) = now;
            job.Revision++;
        }

        await db.SaveChangesAsync(ct);
        await db.Work.Where(w => w.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return new DeleteWorkResponse();
    }

    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var me = await household.MeAsync(User(context), context.CancellationToken);
        return new ListPeopleResponse { People = { (await household.PeopleAsync(context.CancellationToken)).Select(p => new Person { Id = p.Id.ToString(), Name = p.Name, IsMe = p.Id == me?.Id }) } };
    }

    /// <summary>Every consumable there won't be enough of, and when.</summary>
    internal static async Task<IReadOnlyList<(ConsumableEntity Of, Shortage Short)>> ShortagesAsync(TablinumDbContext db, CancellationToken ct) =>
    [
        .. from c in await db.Consumables.AsNoTracking().Include(c => c.Uses).ThenInclude(u => u.Job).ToListAsync(ct)
           let shortage = Shortages.Of(c.Remaining, c.Uses.Select(u => new Need(u.Job.Name, u.Job.NextDue, u.Amount)))
           where shortage is not null
           select (c, shortage),
    ];

    private static System.Security.Claims.ClaimsPrincipal User(ServerCallContext context) => context.GetHttpContext().User;

    /// <summary>The job, held until this transaction is done, and its thing before it.</summary>
    private async Task<JobEntity> LockAsync(string? said, CancellationToken ct)
    {
        var id = Checks.Known(said, "Job");
        var thing = await db.Jobs.Where(j => j.Id == id).Select(j => (Guid?)j.ThingId).FirstOrDefaultAsync(ct);
        if (thing is null || !await db.HoldThingAsync(thing.Value, ct)) throw Checks.NotFound("Job");
        return await db.Jobs.FromSql($"SELECT * FROM tablinum.jobs WHERE id = {id} FOR UPDATE").FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Job");
    }

    /// <summary>Whoever did a job. Deleting one writes to all it did, and so do an undo and deleting the job: one waits for the other from the start.</summary>
    private Task<List<TradeEntity>> HoldTradesAsync(Guid job, CancellationToken ct) =>
        db.Trades.FromSql($"SELECT * FROM tablinum.trades WHERE id IN (SELECT trade_id FROM tablinum.work WHERE job_id = {job}) ORDER BY id FOR KEY SHARE").AsNoTracking().ToListAsync(ct);

    /// <summary>All of them, so none goes before what uses them is saved.</summary>
    private Task<List<ConsumableEntity>> HoldConsumablesAsync(CancellationToken ct) => db.Consumables.FromSql($"SELECT * FROM tablinum.consumables ORDER BY id FOR KEY SHARE").AsNoTracking().ToListAsync(ct);

    /// <summary>Null when it has just been deleted.</summary>
    private Task<ConsumableEntity?> LockConsumableAsync(Guid id, CancellationToken ct) => db.Consumables.FromSql($"SELECT * FROM tablinum.consumables WHERE id = {id} FOR UPDATE").FirstOrDefaultAsync(ct);

    /// <summary>What's said of a job, but for its thing and when it's due.</summary>
    private async Task<(Checks Check, DateOnly? Due)> ApplyAsync(JobEntity job, Job said, CancellationToken ct)
    {
        var check = new Checks();
        job.Name = check.Text("name", said.Name, 80, "Enter what the job is.");
        switch (said.Schedule?.WhenCase)
        {
            case Schedule.WhenOneofCase.Every when said.Schedule.Every is { Unit: Unit.Weeks } e:
                job.Rhythm = new Rhythm.Weeks(check.Number("schedule", e.Count, 1, 520));
                break;
            case Schedule.WhenOneofCase.Every when said.Schedule.Every is { Unit: Unit.Months } e:
                job.Rhythm = new Rhythm.Months(check.Number("schedule", e.Count, 1, 120));
                break;
            case Schedule.WhenOneofCase.Yearly when said.Schedule.Yearly is { Month: >= 1 and <= 12, Day: >= 1 } y && y.Day <= DateTime.DaysInMonth(2024, y.Month):
                job.Rhythm = new Rhythm.Yearly(y.Month, y.Day);
                break;
            case Schedule.WhenOneofCase.Yearly:
                check.Wrong("schedule", "Choose a day that month has.");
                break;
            default:
                check.Wrong("schedule", "Say how often.");
                break;
        }

        job.Steps = [.. said.Steps.Select(s => check.Text("steps", s, 500)).Where(s => s.Length > 0)];
        if (job.Steps.Count > 40) check.Wrong("steps", "Use 40 steps or fewer.");
        job.Minutes = check.Number("minutes", said.Minutes, 0, 6000);
        job.Tools = check.Text("tools", said.Tools, 300);
        job.ManualPage = check.Number("manualPage", said.ManualPage, 0, 9999);
        job.PersonId = check.Id("personId", said.PersonId, "Choose somebody in the household.");
        if (job.PersonId is { } person && (await household.PeopleAsync(ct)).All(p => p.Id != person)) check.Wrong("personId", "Choose somebody in the household.");

        var uses = new Dictionary<Guid, int>();
        foreach (var use in said.Uses)
        {
            if (Guid.TryParse(use.ConsumableId, out var id) && uses.TryAdd(id, check.Number("uses", use.Amount, 1, 999))) continue;
            check.Wrong("uses", "Choose each consumable once.");
        }

        var known = (await HoldConsumablesAsync(ct)).Where(c => uses.ContainsKey(c.Id)).ToList();
        if (known.Count != uses.Count) check.Wrong("uses", "One of those consumables has gone.");
        job.Uses.RemoveAll(u => !uses.ContainsKey(u.ConsumableId));
        foreach (var (id, amount) in uses)
        {
            if (job.Uses.FirstOrDefault(u => u.ConsumableId == id) is { } use) use.Amount = amount;
            else job.Uses.Add(new JobUseEntity { ConsumableId = id, Amount = amount });
        }

        return (check, check.Date("nextDue", said.NextDue));
    }

    private async Task<WorkEntity> RecordAsync(Work said, Guid id, Guid thing, ServerCallContext context, CancellationToken ct)
    {
        var check = new Checks();
        var me = await household.MeAsync(User(context), ct);
        var work = new WorkEntity { Id = id, ThingId = thing, RecordedBy = me?.Id, RecordedAt = clock.Now };
        work.What = check.Text("what", said.What, 80, "Enter what was done.");
        work.DoneOn = check.Date("doneOn", said.DoneOn) ?? clock.Today;
        if (work.DoneOn > clock.Today) check.Wrong("doneOn", "That day hasn't come yet.");
        work.Note = check.Text("note", said.Note, 1000, lines: true);
        work.CostCents = check.Number("costCents", said.CostCents, 0, 100_000_000);
        if (said.CostCents != 0 && !User(context).May(TablinumPermissions.Costs)) check.Wrong("costCents", "Costs are for those who can see them.");
        if (check.Id("tradeId", said.TradeId, "Choose one of the trades.") is { } tradeId)
        {
            if (await db.Trades.FromSql($"SELECT * FROM tablinum.trades WHERE id = {tradeId} FOR KEY SHARE").AsNoTracking().FirstOrDefaultAsync(ct) is { } trade) (work.TradeId, work.TradeName) = (trade.Id, trade.Name);
            else check.Wrong("tradeId", "Choose one of the trades.");
        }

        var by = me;
        if (check.Id("personId", said.PersonId, "Choose somebody in the household.") is { } person)
        {
            by = (await household.PeopleAsync(ct)).FirstOrDefault(p => p.Id == person);
            if (by is null) check.Wrong("personId", "Choose somebody in the household.");
        }

        check.Done();
        (work.PersonId, work.PersonName) = (by?.Id, by?.Name ?? "");
        db.Work.Add(work);
        return work;
    }

    private static bool MayUndo(WorkEntity work, HomePerson? me, ServerCallContext context) =>
        User(context).May(TablinumPermissions.Upkeep) || (me is not null && work.RecordedBy == me.Id && User(context).May(TablinumPermissions.Done));

    private async Task<Work> WorkAsync(WorkEntity work, ServerCallContext context)
    {
        await db.Entry(work).Reference(w => w.Thing).LoadAsync(context.CancellationToken);
        return ToContract(work, await household.MeAsync(User(context), context.CancellationToken), context);
    }

    private static Work ToContract(WorkEntity w, HomePerson? me, ServerCallContext context) => new()
    {
        Id = w.Id.ToString(), ThingId = w.ThingId.ToString(), ThingName = w.Thing.Name, JobId = w.JobId?.ToString() ?? "", What = w.What, DoneOn = w.DoneOn.Iso(), PersonId = w.PersonId?.ToString() ?? "", PersonName = w.PersonName,
        TradeId = w.TradeId?.ToString() ?? "", TradeName = w.TradeName, Note = w.Note, CostCents = User(context).May(TablinumPermissions.Costs) ? w.CostCents : 0, CanUndo = MayUndo(w, me, context),
    };

    private async Task<Job> OneAsync(Guid id, ServerCallContext context) => (await JobsAsync(db.Jobs.Where(j => j.Id == id), context)) is [var job] ? job : throw Checks.NotFound("Job");

    private async Task<IReadOnlyList<Job>> JobsAsync(IQueryable<JobEntity> which, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var people = (await household.PeopleAsync(ct)).ToDictionary(p => p.Id);
        var me = await household.MeAsync(User(context), ct);
        var jobs = await which.AsNoTracking().Include(j => j.Thing).Include(j => j.Uses).ThenInclude(u => u.Consumable).OrderBy(j => j.NextDue).ThenBy(j => j.Name).ThenBy(j => j.Id).ToListAsync(ct);
        return
        [
            .. jobs.Select(j => new Job
            {
                Id = j.Id.ToString(), ThingId = j.ThingId.ToString(), ThingName = j.Thing.Name, Place = j.Thing.Place, Name = j.Name,
                Schedule = j.Rhythm switch
                {
                    Rhythm.Weeks w => new Schedule { Every = new Every { Count = w.Count, Unit = Unit.Weeks } },
                    Rhythm.Months m => new Schedule { Every = new Every { Count = m.Count, Unit = Unit.Months } },
                    Rhythm.Yearly y => new Schedule { Yearly = new Yearly { Month = y.Month, Day = y.Day } },
                    _ => null,
                },
                Steps = { j.Steps }, Minutes = j.Minutes, Tools = j.Tools, ManualPage = j.ManualPage,
                PersonId = j.PersonId?.ToString() ?? "", PersonName = j.PersonId is { } p && people.TryGetValue(p, out var who) ? who.Name : "", IsMine = j.PersonId is not null && j.PersonId == me?.Id,
                NextDue = j.NextDue.Iso(), LastDone = j.LastDone.Iso(), Revision = j.Revision.ToString(CultureInfo.InvariantCulture), Round = j.Round.ToString(CultureInfo.InvariantCulture),
                Uses = { j.Uses.OrderBy(u => u.Consumable.Name, StringComparer.OrdinalIgnoreCase).Select(u => new Use { ConsumableId = u.ConsumableId.ToString(), Amount = u.Amount, Name = u.Consumable.Name, Size = u.Consumable.Size, Left = u.Consumable.Remaining }) },
            }),
        ];
    }
}
