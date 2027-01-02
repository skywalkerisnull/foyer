using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Upkeep;

[Authorize(Policy = Policies.Member)]
public sealed class UpkeepGrpcService(TablinumDbContext db, HomeClock clock, IPeople home, INotifier notifier, ISettings settings) : UpkeepService.UpkeepServiceBase
{
    private int Early => settings.Get(TablinumSettings.EarlyCounts);

    public override async Task<GetOverviewResponse> GetOverview(GetOverviewRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var today = clock.Today;
        var me = await home.MeAsync(User(context), ct);
        var jobs = await JobsAsync(db.Jobs.Where(j => j.PersonId == null || (me != null && j.PersonId == me.Id)), context);
        var soon = today.AddDays(settings.Get(TablinumSettings.WarrantyNotice));
        var ending = await db.Things.AsNoTracking().Where(t => t.WarrantyUntil >= today && t.WarrantyUntil <= soon).OrderBy(t => t.WarrantyUntil).ThenBy(t => t.Name).ToListAsync(ct);
        var short_ = await ShortagesAsync(db, settings.Get(TablinumSettings.SpareBattery), ct);
        var buy = today.AddDays(settings.Get(TablinumSettings.BuyNotice));
        return new GetOverviewResponse
        {
            Today = today.Iso(),
            Due = { jobs.Where(j => string.CompareOrdinal(On(j), today.Iso()) <= 0) },
            Next = jobs.FirstOrDefault(j => string.CompareOrdinal(On(j), today.Iso()) > 0),
            WarrantiesEnding = { ending.Select(t => new WarrantyEnding { ThingId = t.Id.ToString(), ThingName = t.Name, Until = t.WarrantyUntil.Iso() }) },
            ToBuy = { short_.Where(s => s.Short.By is null || s.Short.By <= buy).OrderBy(s => s.Short.By ?? DateOnly.MaxValue).ThenBy(s => s.Of.Name).Select(s => new ToBuy { ConsumableId = s.Of.Id.ToString(), Name = s.Of.Name, Size = s.Of.Size, ShortBy = s.Short.ShortBy, NeededBy = s.Short.By.Iso(), NeededFor = s.Short.For }) },
            Things = await db.Things.CountAsync(ct),
            Jobs = await db.Jobs.CountAsync(j => !(j.Once && j.NextDue == null), ct),
            Batteries = await db.Rooms.CountAsync(r => r.BatteryCount > 0, ct),
        };
    }

    public override async Task<ListJobsResponse> ListJobs(ListJobsRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var (from, to) = (check.Date("dueFrom", request.DueFrom), check.Date("dueTo", request.DueTo));
        var thing = check.Id("thingId", request.ThingId, "There's no such thing.");
        check.Done();
        var of = db.Jobs.Where(j => thing == null || j.ThingId == thing || j.Also.Any(a => a.ThingId == thing));
        return new ListJobsResponse { Jobs = { await JobsAsync(of, context, j => j.Day is { } day ? (from is null || day >= from) && (to is null || day <= to) : request.All && from is null && to is null) } };
    }

    public override async Task<GetJobResponse> GetJob(GetJobRequest request, ServerCallContext context) => new() { Job = await OneAsync(Checks.Known(request.Id, "Job"), context) };

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<CreateJobResponse> CreateJob(CreateJobRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var said = request.Job ?? new Job();
        var job = new JobEntity { Id = Guid.CreateVersion7(), CreatedAt = clock.Now, UpdatedAt = clock.Now };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // All of a round's things before anything else, in the one order.
        var held = await db.HoldThingsAsync(Things(said), ct);
        var (check, due) = await ApplyAsync(job, said, ct);
        if (said.ThingId.Length > 0 && !(Parsed(said.ThingId) is { } its && held.Contains(its))) check.Wrong("thingId", "Choose a thing.");
        else if (said.ThingId.Length > 0) job.ThingId = Guid.Parse(said.ThingId);
        else job.Place = check.Text("place", said.Place, 60);
        await CoversAsync(job, said, check, ct);
        if (said.Booking is { } coming)
        {
            var booking = await BookingAsync(new BookingEntity { Id = Guid.CreateVersion7() }, coming, null, check, context, ct);
            job.Bookings.Add(booking);
            if (job.Once) due ??= booking.On;
        }

        if (job.Once && due is null) check.Wrong("nextDue", "Enter the day.");
        check.Done();
        (job.NextDue, job.DueBy) = job.WhenNeeded ? (null, DueBy.Schedule) : (due ?? UpkeepDates.First(job.Rhythm, null, clock.Today, Early), due is null ? DueBy.Schedule : DueBy.Person);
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
        var job = await LockAsync(request.Job?.Id, ct, request.Job);
        Checks.Unchanged(request.Job!.Revision, job.Revision);
        await HoldConsumablesAsync(ct);
        await db.Entry(job).Collection(j => j.Uses).LoadAsync(ct);
        await db.Entry(job).Collection(j => j.Also).LoadAsync(ct);
        var (rhythm, was, over) = (job.Rhythm, job.NextDue, job.IsOver);
        var (check, due) = await ApplyAsync(job, request.Job, ct);
        if (job.ThingId is null) job.Place = check.Text("place", request.Job.Place, 60);
        await CoversAsync(job, request.Job, check, ct);
        over = over && job.Once;
        if (over && due is not null) check.Wrong("nextDue", "This is done. Add another job for another day.");
        else if (job.Once && !over && due is null) check.Wrong("nextDue", "Enter the day.");
        check.Done();
        if (job.WhenNeeded) (job.NextDue, job.DueBy) = (null, DueBy.Schedule);
        else if (job.Once) (job.NextDue, job.DueBy) = (due, over ? DueBy.Done : due == was ? job.DueBy : DueBy.Person);
        else if (due is not { } said || (said == was && job.Rhythm != rhythm)) (job.NextDue, job.DueBy) = (UpkeepDates.First(job.Rhythm, job.LastDone, clock.Today, Early), DueBy.Schedule);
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
        if (job.IsOver) throw Checks.Invalid("round", "Somebody has already said this is done.");
        var said = new Work { DoneOn = request.DoneOn, PersonId = request.PersonId, TradeId = request.TradeId, Note = request.Note, CostCents = request.CostCents };
        var work = await FinishAsync(job, said, context, ct);
        // Before its thing is let go: somebody may be waiting to delete it.
        var answer = new FinishJobResponse { Job = await OneAsync(job.Id, context), Work = await WorkAsync(work, context) };
        await transaction.CommitAsync(ct);
        await WithdrawAsync(job.Id);
        return answer;
    }

    /// <summary>The job is done: the record of it, what it used, its next day, and what was waiting on it. It's held already.</summary>
    private async Task<WorkEntity> FinishAsync(JobEntity job, Work said, ServerCallContext context, CancellationToken ct)
    {
        said.What = job.Name;
        var work = await RecordAsync(said, Guid.CreateVersion7(), job.ThingId, job.Place, context, ct);
        (work.JobId, work.DueBefore, work.DueByBefore, work.DoneBefore) = (job.Id, job.NextDue, job.DueBy, job.LastDone);
        (job.NextDue, job.LastDone, job.DueBy) = UpkeepDates.Finish(job.Rhythm, new(job.NextDue, job.LastDone, job.DueBy), work.DoneOn, Early);
        work.DueAfter = job.NextDue;
        job.Revision++;
        job.Round++;
        // Who came, and what was said of each room, go with the record.
        foreach (var booking in await db.Bookings.Where(b => b.JobId == job.Id && b.WorkId == null).ToListAsync(ct)) booking.WorkId = work.Id;
        if (await RoomsAsync(job, ct) is { Count: > 0 } rooms)
        {
            var checks = await db.RoomChecks.Where(c => c.JobId == job.Id && c.WorkId == null).ToListAsync(ct);
            foreach (var check in checks) check.WorkId = work.Id;
            work.RoomsChecked = rooms.Count(r => checks.Any(c => c.RoomId == r.Id));
            var many = rooms.Select(r => r.ThingId).Distinct().Count() > 1;
            work.RoomsLeft = [.. rooms.Where(r => checks.All(c => c.RoomId != r.Id)).Select(r => many ? $"{r.Name} ({r.Thing.Name})" : r.Name)];
        }

        if (job is { ForBattery: true, RoomId: { } room }) db.BatteryChanges.Add(new BatteryChangeEntity { Id = Guid.CreateVersion7(), RoomId = room, On = work.DoneOn, WorkId = work.Id, RecordedAt = clock.Now });
        foreach (var use in await db.JobUses.Where(u => u.JobId == job.Id).OrderBy(u => u.ConsumableId).ToListAsync(ct))
        {
            if (await LockConsumableAsync(use.ConsumableId, ct) is not { } one) continue;
            var took = Take(one, use.Amount);
            if (took > 0) work.Uses.Add(new WorkUseEntity { ConsumableId = one.Id, Amount = took });
        }

        await db.SaveChangesAsync(ct);
        return work;
    }

    /// <summary>As many as there are, when there aren't enough.</summary>
    private static int Take(ConsumableEntity one, int amount)
    {
        var took = Math.Min(one.Remaining, amount);
        if (took == 0) return 0;
        one.Remaining -= took;
        one.Revision++;
        return took;
    }

    private static void PutBack(ConsumableEntity one, int amount)
    {
        one.Remaining = Math.Min(ConsumableGrpcService.Most, one.Remaining + amount);
        one.Revision++;
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<BookJobResponse> BookJob(BookJobRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockAsync(request.Id, ct);
        Checks.Unchanged(request.Revision, job.Revision);
        if (job.IsOver) throw Checks.Invalid("booking.on", "This is done. Add another job for another day.");
        var was = await db.Bookings.FirstOrDefaultAsync(b => b.JobId == job.Id && b.WorkId == null, ct);
        var before = was is null ? default : (was.On, was.From, was.Until);
        var check = new Checks();
        var booking = await BookingAsync(was ?? new BookingEntity { Id = Guid.CreateVersion7(), JobId = job.Id }, request.Booking ?? new Booking(), was?.On, check, context, ct);
        check.Done();
        if (was is null) db.Bookings.Add(booking);
        job.Revision++;
        job.UpdatedAt = clock.Now;
        await db.SaveChangesAsync(ct);
        var answer = new BookJobResponse { Job = await OneAsync(job.Id, context) };
        await transaction.CommitAsync(ct);
        // What people were told is of another day or time now.
        if (was is null || before != (booking.On, booking.From, booking.Until)) await WithdrawAsync(job.Id);
        return answer;
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<CancelBookingResponse> CancelBooking(CancelBookingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockAsync(request.Id, ct);
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.JobId == job.Id && b.WorkId == null, ct);
        // Pressed twice, it's cancelled.
        if (booking is null) return new CancelBookingResponse { Job = await OneAsync(job.Id, context) };
        Checks.Unchanged(request.Revision, job.Revision);
        db.Bookings.Remove(booking);
        job.Revision++;
        job.UpdatedAt = clock.Now;
        await db.SaveChangesAsync(ct);
        var answer = new CancelBookingResponse { Job = await OneAsync(job.Id, context) };
        await transaction.CommitAsync(ct);
        await WithdrawAsync(job.Id);
        return answer;
    }

    /// <summary>What's said of a booking, and who's coming, added when they aren't one of the trades yet.</summary>
    private async Task<BookingEntity> BookingAsync(BookingEntity booking, Booking said, DateOnly? was, Checks check, ServerCallContext context, CancellationToken ct)
    {
        var on = check.Date("booking.on", said.On);
        if (on is null) check.Wrong("booking.on", "Enter the day.");
        else if (on < clock.Today && on != was) check.Wrong("booking.on", "That day has gone. If it was done, say so instead.");
        booking.On = on ?? default;
        (booking.From, booking.Until) = (check.Time("booking.from", said.From), check.Time("booking.until", said.Until));
        if (booking.Until is not null && booking.From is null) check.Wrong("booking.from", "Enter when it starts too.");
        else if (booking.Until < booking.From) check.Wrong("booking.until", "That's before it starts.");
        booking.Note = check.Text("booking.note", said.Note, 300, lines: true);
        // Whoever can't see what it's expected to cost doesn't change that by moving it.
        if (User(context).May(TablinumPermissions.Costs)) booking.CostCents = check.Number("booking.costCents", said.CostCents, 0, 100_000_000);
        else if (said.CostCents != 0) check.Wrong("booking.costCents", "Costs are for those who can see them.");
        booking.TradeId = null;
        if (check.Id("booking.tradeId", said.TradeId, "Choose one of the trades.") is { } id)
        {
            if (await db.Trades.Where(t => t.Id == id).ForKeyShare().AsNoTracking().FirstOrDefaultAsync(ct) is not null) booking.TradeId = id;
            else check.Wrong("booking.tradeId", "Choose one of the trades.");
        }
        else if (said.TradeName.Trim().Length > 0)
        {
            var (name, phone) = (check.Text("booking.tradeName", said.TradeName, 80), TradeGrpcService.Phone(check, "booking.tradePhone", said.TradePhone));
            var known = (await db.Trades.OrderBy(t => t.Id).ForKeyShare().AsNoTracking().ToListAsync(ct)).FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) && (phone.Length == 0 || t.Phone == phone));
            if (known is null) db.Trades.Add(known = new TradeEntity { Id = Guid.CreateVersion7(), Name = name, Phone = phone });
            booking.TradeId = known.Id;
        }
        else if (said.TradePhone.Trim().Length > 0)
        {
            check.Wrong("booking.tradeName", "Whose number is it?");
        }

        return booking;
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<CheckRoomResponse> CheckRoom(CheckRoomRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockAsync(request.Id, ct);
        if (request.Round.Length == 0) throw Checks.Invalid("round", "Send the job's round, so an older one isn't changed.");
        if (job.IsOver || request.Round != job.Round.ToString(CultureInfo.InvariantCulture)) throw Checks.Invalid("round", "This round has been finished since.");
        var id = Checks.Known(request.RoomId, "Room");
        var rooms = await RoomsAsync(job, ct);
        if (rooms.FirstOrDefault(r => r.Id == id) is not { } room || (await db.Rooms.Where(r => r.Id == id).ForKeyShare().AsNoTracking().ToListAsync(ct)).Count == 0) throw Checks.NotFound("Room");
        var check = new Checks();
        if (!Enum.IsDefined(request.Result)) check.Wrong("result", "Say how it was.");
        var note = request.Result == RoomResult.NeedsSomething ? check.Text("note", request.Note, 60, "Say what it needs.") : "";
        var on = check.Date("on", request.On) ?? clock.Today;
        if (on > clock.Today) check.Wrong("on", "That day hasn't come yet.");
        check.Done();

        var was = await db.RoomChecks.FirstOrDefaultAsync(c => c.JobId == job.Id && c.RoomId == id && c.WorkId == null, ct);
        var gone = new List<Guid>();
        WorkEntity? work = null;
        // Said again, it's as it was.
        if (was is null ? request.Result != RoomResult.Unspecified : (was.Result, was.Note) != ((short)request.Result, note))
        {
            if (was is not null) gone.AddRange(await TakeBackAsync(was, ct));
            if (request.Result != RoomResult.Unspecified)
            {
                var said = new RoomCheckEntity { Id = Guid.CreateVersion7(), JobId = job.Id, RoomId = id, Result = (short)request.Result, Note = note };
                if (request.Result == RoomResult.NeedsSomething) said.MadeJobId = MakeFor(room, note).Id;
                db.RoomChecks.Add(said);
                if (request.Result == RoomResult.BatteryChanged) gone.AddRange(await ChangedAsync(room, said, on, ct));
            }

            await db.SaveChangesAsync(ct);
            var ids = rooms.Select(r => r.Id).ToList();
            if (await db.RoomChecks.CountAsync(c => c.JobId == job.Id && c.WorkId == null && ids.Contains(c.RoomId), ct) == rooms.Count) work = await FinishAsync(job, new Work { DoneOn = on.Iso() }, context, ct);
        }

        var answer = new CheckRoomResponse { Job = await OneAsync(job.Id, context), Work = work is null ? null : await WorkAsync(work, context) };
        await transaction.CommitAsync(ct);
        if (work is not null) gone.Add(job.Id);
        foreach (var one in gone) await WithdrawAsync(one);
        return answer;
    }

    /// <summary>A job one room needs, done once. It's wanted from today, and anyone's.</summary>
    private JobEntity MakeFor(RoomEntity room, string name)
    {
        var job = new JobEntity { Id = Guid.CreateVersion7(), ThingId = room.ThingId, RoomId = room.Id, Place = room.Name, Name = name, Once = true, NextDue = clock.Today, DueBy = DueBy.Person, CreatedAt = clock.Now, UpdatedAt = clock.Now };
        db.Jobs.Add(job);
        return job;
    }

    /// <summary>The battery was changed on the round. A job to change it, if somebody had said it was low, has nothing left to do. Answers with what has gone.</summary>
    private async Task<IReadOnlyList<Guid>> ChangedAsync(RoomEntity room, RoomCheckEntity said, DateOnly on, CancellationToken ct)
    {
        // Held before the battery, as finishing it does.
        var low = await db.Jobs.Where(j => j.RoomId == room.Id && j.ForBattery && j.NextDue != null).OrderBy(j => j.Id).ForUpdate().ToListAsync(ct);
        var change = new BatteryChangeEntity { Id = Guid.CreateVersion7(), RoomId = room.Id, On = on, CheckId = said.Id, RecordedAt = clock.Now };
        if (room is { BatteryId: { } battery, BatteryCount: > 0 } && await LockConsumableAsync(battery, ct) is { } one) (change.ConsumableId, change.Took) = (one.Id, Take(one, room.BatteryCount));
        db.BatteryChanges.Add(change);
        db.Jobs.RemoveRange(low);
        return [.. low.Select(j => j.Id)];
    }

    /// <summary>As if it hadn't been said. A job it made that has been done since stays.</summary>
    private async Task<IReadOnlyList<Guid>> TakeBackAsync(RoomCheckEntity was, CancellationToken ct)
    {
        List<JobEntity> made = was.MadeJobId is { } id ? await db.Jobs.Where(j => j.Id == id && j.LastDone == null).ForUpdate().ToListAsync(ct) : [];
        foreach (var change in await db.BatteryChanges.Where(c => c.CheckId == was.Id).ToListAsync(ct))
        {
            if (change.ConsumableId is { } battery && await LockConsumableAsync(battery, ct) is { } one) PutBack(one, change.Took);
            db.BatteryChanges.Remove(change);
        }

        db.Jobs.RemoveRange(made);
        db.RoomChecks.Remove(was);
        // Before another is said of the same room.
        await db.SaveChangesAsync(ct);
        return [.. made.Select(j => j.Id)];
    }

    /// <summary>The rooms a round goes to: its thing's and then the others', in the order they were added. None when they aren't in several.</summary>
    private async Task<IReadOnlyList<RoomEntity>> RoomsAsync(JobEntity job, CancellationToken ct)
    {
        if (job is not { IsRound: true, ThingId: { } first }) return [];
        List<Guid> things = [first, .. await db.JobThings.Where(a => a.JobId == job.Id).Select(a => a.ThingId).ToListAsync(ct)];
        return InOrder(await db.Rooms.AsNoTracking().Include(r => r.Thing).Where(r => things.Contains(r.ThingId)).ToListAsync(ct), first);
    }

    private static IReadOnlyList<RoomEntity> InOrder(IEnumerable<RoomEntity> rooms, Guid? first) =>
        [.. rooms.OrderBy(r => r.ThingId != first).ThenBy(r => r.Thing.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ThingId).ThenBy(r => r.Position).ThenBy(r => r.Id)];

    /// <summary>Takes what people were told of it off their lists. It's saved by now, so whoever asked may have gone.</summary>
    private Task WithdrawAsync(Guid job) => notifier.WithdrawAsync(TablinumModule.Id, Reminders.About(job.ToString()), ct: CancellationToken.None);

    public override async Task<ListWorkResponse> ListWork(ListWorkRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var (thing, job, trade) = (check.Id("thingId", request.ThingId, "There's no such thing."), check.Id("jobId", request.JobId, "There's no such job."), check.Id("tradeId", request.TradeId, "There's no such trade."));
        var limit = check.Number("limit", request.Limit, 0, 200) is 0 ? settings.Get(TablinumSettings.WorkPage, Whom.Platform) : request.Limit;
        check.Done();
        var work = await db.Work.AsNoTracking().Include(w => w.Thing).Where(w => (thing == null || w.ThingId == thing || db.JobThings.Any(a => a.JobId == w.JobId && a.ThingId == thing)) && (job == null || w.JobId == job) && (trade == null || w.TradeId == trade))
            .OrderByDescending(w => w.DoneOn).ThenByDescending(w => w.RecordedAt).Take(limit).ToListAsync(context.CancellationToken);
        var me = await home.MeAsync(User(context), context.CancellationToken);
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
        Guid? thing = said.ThingId.Length == 0 ? null : Guid.TryParse(said.ThingId, out var known) && await db.HoldThingAsync(known, ct) ? known : throw Checks.Invalid("thingId", "Choose a thing.");
        var there = await db.Work.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct);
        var work = await RecordAsync(said, id, thing, thing is null ? said.Place : "", context, ct);
        if (there is not null)
        {
            // Sent twice: it's been recorded, as this.
            if ((there.ThingId, there.Place, there.JobId, there.RecordedBy, there.What, there.DoneOn, there.PersonId, there.TradeId, there.Note, there.CostCents) != (thing, work.Place, null, work.RecordedBy, work.What, work.DoneOn, work.PersonId, work.TradeId, work.Note, work.CostCents)) throw Checks.Invalid("id", Checks.Saved);
            db.ChangeTracker.Clear();
            return new RecordWorkResponse { Work = await WorkAsync(await db.Work.FirstAsync(w => w.Id == id, ct), context) };
        }

        await db.SaveNewAsync("id", ct);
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
        if (of is null || (of.ThingId is { } its && !await db.HoldThingAsync(its, ct))) throw Checks.NotFound("Record");
        var job = of.JobId is null ? null : await db.Jobs.Where(j => j.Id == of.JobId).ForUpdate().FirstOrDefaultAsync(ct);
        if (job is not null) await HoldTradesAsync(job.Id, ct);
        var work = (await db.Work.Where(w => w.Id == id).ForUpdate().AsNoTracking().Include(w => w.Uses).ToListAsync(ct)).SingleOrDefault() ?? throw Checks.NotFound("Record");
        if (!MayUndo(work, await home.MeAsync(User(context), ct), context)) throw Checks.NotYours();
        foreach (var use in work.Uses.OrderBy(u => u.ConsumableId))
        {
            if (await LockConsumableAsync(use.ConsumableId, ct) is not { } one) continue;
            PutBack(one, use.Amount);
        }

        if (job is not null)
        {
            var all = await db.Work.Where(w => w.JobId == job.Id).OrderBy(w => w.RecordedAt).ThenBy(w => w.Id).ToListAsync(ct);
            var (rest, now) = UpkeepDates.Without(job.Rhythm, [.. all.Select(w => new Finished(w.Id, w.DoneOn, new(w.DueBefore, w.DoneBefore, w.DueByBefore), w.DueAfter))], id, new(job.NextDue, job.LastDone, job.DueBy), Early);
            foreach (var stays in rest)
            {
                var record = all.Single(w => w.Id == stays.Id);
                (record.DueBefore, record.DoneBefore, record.DueByBefore, record.DueAfter) = (stays.Before.Due, stays.Before.Done, stays.Before.By, stays.DueAfter);
            }

            (job.NextDue, job.LastDone, job.DueBy) = now;
            job.Revision++;
            // Who came and what was said of the rooms are still to come and being said again, unless there's something newer.
            var latest = all[^1].Id == id;
            if (!latest || await db.Bookings.AnyAsync(b => b.JobId == job.Id && b.WorkId == null, ct)) await db.Bookings.Where(b => b.WorkId == id).ExecuteDeleteAsync(ct);
            if (!latest || await db.RoomChecks.AnyAsync(c => c.JobId == job.Id && c.WorkId == null, ct)) await db.RoomChecks.Where(c => c.WorkId == id).ExecuteDeleteAsync(ct);
        }

        await db.SaveChangesAsync(ct);
        await db.Work.Where(w => w.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return new DeleteWorkResponse();
    }

    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var me = await home.MeAsync(User(context), context.CancellationToken);
        return new ListPeopleResponse { People = { (await home.AllAsync(context.CancellationToken)).Everyone.Select(p => new Person { Id = p.Id.ToString(), Name = p.Name, IsMe = p.Id == me?.Id }) } };
    }

    /// <summary>Every consumable there won't be enough of, and when.</summary>
    internal static async Task<IReadOnlyList<(ConsumableEntity Of, Shortage Short)>> ShortagesAsync(TablinumDbContext db, bool spare, CancellationToken ct) =>
    [
        .. from c in await ConsumableGrpcService.WithNeeds(db).ToListAsync(ct)
           let shortage = ConsumableGrpcService.ShortageOf(c, spare)
           where shortage is not null
           select (c, shortage),
    ];

    private static System.Security.Claims.ClaimsPrincipal User(ServerCallContext context) => context.GetHttpContext().User;

    /// <summary>The job, held until this transaction is done, and its things before it.</summary>
    private async Task<JobEntity> LockAsync(string? said, CancellationToken ct, Job? becoming = null)
    {
        var id = Checks.Known(said, "Job");
        var of = await db.Jobs.Where(j => j.Id == id).Select(j => new { j.ThingId, Also = j.Also.Select(a => a.ThingId).ToList() }).FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Job");
        if (of.ThingId is { } thing && !(await db.HoldThingsAsync([thing, .. of.Also, .. becoming is null ? [] : Things(becoming)], ct)).Contains(thing)) throw Checks.NotFound("Job");
        return await db.Jobs.Where(j => j.Id == id).ForUpdate().FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Job");
    }

    /// <summary>Whoever did a job. Deleting one writes to all it did, and so do an undo and deleting the job: one waits for the other from the start.</summary>
    private Task<List<Guid>> HoldTradesAsync(Guid job, CancellationToken ct) =>
        db.Trades.Where(t => db.Work.Where(w => w.JobId == job).Select(w => w.TradeId).Contains(t.Id) || db.Bookings.Any(b => b.JobId == job && b.TradeId == t.Id)).OrderBy(t => t.Id).ForKeyShare().Select(t => t.Id).ToListAsync(ct);

    /// <summary>All of them, so none goes before what uses them is saved.</summary>
    private Task<List<Guid>> HoldConsumablesAsync(CancellationToken ct) => db.Consumables.OrderBy(c => c.Id).ForKeyShare().Select(c => c.Id).ToListAsync(ct);

    /// <summary>Null when it has just been deleted.</summary>
    private Task<ConsumableEntity?> LockConsumableAsync(Guid id, CancellationToken ct) => db.Consumables.Where(c => c.Id == id).ForUpdate().FirstOrDefaultAsync(ct);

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
            case Schedule.WhenOneofCase.Once:
                job.Rhythm = new Rhythm.Once();
                break;
            case Schedule.WhenOneofCase.WhenNeeded:
                job.Rhythm = new Rhythm.WhenNeeded();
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
        if (job.PersonId is { } person && (await home.AllAsync(ct)).Find(person) is null) check.Wrong("personId", "Choose somebody in the household.");

        var uses = new Dictionary<Guid, int>();
        foreach (var use in said.Uses)
        {
            if (Guid.TryParse(use.ConsumableId, out var id) && uses.TryAdd(id, check.Number("uses", use.Amount, 1, 999))) continue;
            check.Wrong("uses", "Choose each consumable once.");
        }

        var known = (await HoldConsumablesAsync(ct)).Count(uses.ContainsKey);
        if (known != uses.Count) check.Wrong("uses", "One of those consumables has gone.");
        job.Uses.RemoveAll(u => !uses.ContainsKey(u.ConsumableId));
        foreach (var (id, amount) in uses)
        {
            if (job.Uses.FirstOrDefault(u => u.ConsumableId == id) is { } use) use.Amount = amount;
            else job.Uses.Add(new JobUseEntity { ConsumableId = id, Amount = amount });
        }

        return (check, check.Date("nextDue", said.NextDue));
    }

    /// <summary>All the things a job says it's for.</summary>
    private static List<Guid> Things(Job said) => [.. (said.Also?.Things.Select(t => t.ThingId) ?? []).Append(said.ThingId).Select(Parsed).OfType<Guid>()];

    private static Guid? Parsed(string said) => Guid.TryParse(said, out var id) ? id : null;

    /// <summary>The other things its round covers, when that's said. Its own is held already, and these are as they're found.</summary>
    private async Task CoversAsync(JobEntity job, Job said, Checks check, CancellationToken ct)
    {
        if (said.Also is null) return;
        var ids = said.Also.Things.Select(t => Parsed(t.ThingId)).ToHashSet();
        ids.Remove(job.ThingId);
        if (ids.Count > 0 && job.ThingId is null) check.Wrong("also", "Choose what it's for first.");
        else if (ids.Count > 20) check.Wrong("also", "Use 20 things or fewer.");
        else if (ids.Contains(null) || (await db.HoldThingsAsync([.. ids.OfType<Guid>()], ct)).Count != ids.Count) check.Wrong("also", "One of those things has gone.");
        else
        {
            job.Also.RemoveAll(a => !ids.Contains(a.ThingId));
            foreach (var id in ids.OfType<Guid>().Where(i => job.Also.All(a => a.ThingId != i))) job.Also.Add(new JobThingEntity { ThingId = id });
        }
    }

    private async Task<WorkEntity> RecordAsync(Work said, Guid id, Guid? thing, string place, ServerCallContext context, CancellationToken ct)
    {
        var check = new Checks();
        var me = await home.MeAsync(User(context), ct);
        var work = new WorkEntity { Id = id, ThingId = thing, RecordedBy = me?.Id, RecordedAt = clock.Now };
        work.Place = check.Text("place", place, 60);
        work.What = check.Text("what", said.What, 80, "Enter what was done.");
        work.DoneOn = check.Date("doneOn", said.DoneOn) ?? clock.Today;
        if (work.DoneOn > clock.Today) check.Wrong("doneOn", "That day hasn't come yet.");
        work.Note = check.Text("note", said.Note, 1000, lines: true);
        work.CostCents = check.Number("costCents", said.CostCents, 0, 100_000_000);
        if (said.CostCents != 0 && !User(context).May(TablinumPermissions.Costs)) check.Wrong("costCents", "Costs are for those who can see them.");
        if (check.Id("tradeId", said.TradeId, "Choose one of the trades.") is { } tradeId)
        {
            if (await db.Trades.Where(t => t.Id == tradeId).ForKeyShare().AsNoTracking().FirstOrDefaultAsync(ct) is { } trade) (work.TradeId, work.TradeName) = (trade.Id, trade.Name);
            else check.Wrong("tradeId", "Choose one of the trades.");
        }

        var by = me;
        if (check.Id("personId", said.PersonId, "Choose somebody in the household.") is { } person)
        {
            by = (await home.AllAsync(ct)).Find(person);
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
        return ToContract(work, await home.MeAsync(User(context), context.CancellationToken), context);
    }

    private static Work ToContract(WorkEntity w, HomePerson? me, ServerCallContext context) => new()
    {
        Id = w.Id.ToString(), ThingId = w.ThingId?.ToString() ?? "", ThingName = w.Thing?.Name ?? "", Place = w.Place, RoomsChecked = w.RoomsChecked, RoomsLeft = { w.RoomsLeft }, JobId = w.JobId?.ToString() ?? "", What = w.What, DoneOn = w.DoneOn.Iso(), PersonId = w.PersonId?.ToString() ?? "", PersonName = w.PersonName,
        TradeId = w.TradeId?.ToString() ?? "", TradeName = w.TradeName, Note = w.Note, CostCents = User(context).May(TablinumPermissions.Costs) ? w.CostCents : 0, CanUndo = MayUndo(w, me, context),
    };

    internal async Task<Job> OneAsync(Guid id, ServerCallContext context) => (await JobsAsync(db.Jobs.Where(j => j.Id == id), context, _ => true)) is [var job] ? job : throw Checks.NotFound("Job");

    /// <summary>The day a job is on, as the API says it: booked, it's only on that day.</summary>
    private static string On(Job job) => job.Booking?.On ?? job.NextDue;

    private async Task<IReadOnlyList<Job>> JobsAsync(IQueryable<JobEntity> which, ServerCallContext context, Func<JobEntity, bool>? keep = null)
    {
        var ct = context.CancellationToken;
        var people = await home.AllAsync(ct);
        var me = await home.MeAsync(User(context), ct);
        var costs = User(context).May(TablinumPermissions.Costs);
        List<JobEntity> jobs = [.. (await which.AsNoTracking().Include(j => j.Thing).Include(j => j.Uses).ThenInclude(u => u.Consumable).Include(j => j.Bookings.Where(b => b.WorkId == null)).ThenInclude(b => b.Trade).Include(j => j.Also).ThenInclude(a => a.Thing)
            .ToListAsync(ct)).Where(j => keep is null ? j.Day is not null : keep(j)).OrderBy(j => j.Day ?? DateOnly.MaxValue).ThenBy(j => j.Name, StringComparer.OrdinalIgnoreCase).ThenBy(j => j.Id)];
        // A round's rooms, and what has been said of them so far.
        var rounds = jobs.Where(j => j is { IsRound: true, IsOver: false }).ToList();
        var (ids, things) = (rounds.Select(j => j.Id).ToList(), rounds.SelectMany(j => j.Also.Select(a => a.ThingId).Append(j.ThingId!.Value)).Distinct().ToList());
        var rooms = (things.Count == 0 ? [] : await db.Rooms.AsNoTracking().Include(r => r.Thing).Where(r => things.Contains(r.ThingId)).ToListAsync(ct)).ToLookup(r => r.ThingId);
        var checks = rooms.Count == 0 ? [] : (await db.RoomChecks.AsNoTracking().Where(c => c.WorkId == null && ids.Contains(c.JobId)).ToListAsync(ct)).ToDictionary(c => (c.JobId, c.RoomId));
        return
        [
            .. jobs.Select(j => new Job
            {
                Id = j.Id.ToString(), ThingId = j.ThingId?.ToString() ?? "", ThingName = j.Thing?.Name ?? "", Place = j.Place.Length > 0 ? j.Place : j.Thing?.Place ?? "", Name = j.Name, IsOver = j.IsOver,
                RoomId = j.RoomId?.ToString() ?? "", IsBatteryChange = j.ForBattery,
                Booking = j.Booking is not { } b ? null : new Booking
                {
                    On = b.On.Iso(), From = b.From.Iso(), Until = b.Until.Iso(), TradeId = b.TradeId?.ToString() ?? "", TradeName = b.Trade?.Name ?? "", TradePhone = b.Trade?.Phone ?? "", Note = b.Note, CostCents = costs ? b.CostCents : 0,
                },
                Also = j.Also.Count == 0 ? null : new OtherThings { Things = { j.Also.OrderBy(a => a.Thing.Name, StringComparer.OrdinalIgnoreCase).Select(a => new OtherThing { ThingId = a.ThingId.ToString(), ThingName = a.Thing.Name }) } },
                Rooms =
                {
                    from r in j is { IsRound: true, IsOver: false } ? InOrder(j.Also.Select(a => a.ThingId).Append(j.ThingId!.Value).SelectMany(t => rooms[t]), j.ThingId) : []
                    let c = checks.GetValueOrDefault((j.Id, r.Id))
                    select new RoomCheck { RoomId = r.Id.ToString(), RoomName = r.Name, ThingId = r.ThingId.ToString(), ThingName = r.Thing.Name, About = r.Note, HasBattery = r.BatteryCount > 0, Result = (RoomResult)(c?.Result ?? 0), Note = c?.Note ?? "" },
                },
                Schedule = j.Rhythm switch
                {
                    Rhythm.Weeks w => new Schedule { Every = new Every { Count = w.Count, Unit = Unit.Weeks } },
                    Rhythm.Months m => new Schedule { Every = new Every { Count = m.Count, Unit = Unit.Months } },
                    Rhythm.Yearly y => new Schedule { Yearly = new Yearly { Month = y.Month, Day = y.Day } },
                    Rhythm.Once => new Schedule { Once = new Once() },
                    Rhythm.WhenNeeded => new Schedule { WhenNeeded = new WhenNeeded() },
                    _ => null,
                },
                Steps = { j.Steps }, Minutes = j.Minutes, Tools = j.Tools, ManualPage = j.ManualPage,
                PersonId = j.PersonId?.ToString() ?? "", PersonName = people.Find(j.PersonId)?.Name ?? "", IsMine = j.PersonId is not null && j.PersonId == me?.Id,
                NextDue = j.NextDue.Iso(), LastDone = j.LastDone.Iso(), Revision = j.Revision.ToString(CultureInfo.InvariantCulture), Round = j.Round.ToString(CultureInfo.InvariantCulture),
                Uses = { j.Uses.OrderBy(u => u.Consumable.Name, StringComparer.OrdinalIgnoreCase).Select(u => new Use { ConsumableId = u.ConsumableId.ToString(), Amount = u.Amount, Name = u.Consumable.Name, Size = u.Consumable.Size, Left = u.Consumable.Remaining }) },
            }),
        ];
    }
}
