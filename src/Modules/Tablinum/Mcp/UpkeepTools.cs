using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Web;

namespace Tablinum.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<Repeats>))]
public enum Repeats { Weeks, Months, Yearly, Once, WhenNeeded }

[JsonConverter(typeof(JsonStringEnumConverter<RoomSays>))]
public enum RoomSays { Unspecified, Fine, BatteryChanged, NeedsSomething }

/// <summary>A consumable a job uses.</summary>
public sealed record UseInput([property: Description("From list_consumables.")] string ConsumableId, int Amount = 1);

/// <summary>Somebody coming to do a job.</summary>
public sealed record BookingInput([property: Description("The day, YYYY-MM-DD.")] string On, [property: Description("By the house's clock, 24 hours: 09:00.")] string? From = null, string? Until = null, [property: Description("From list_trades.")] string? TradeId = null,
    [property: Description("Somebody who isn't one of the trades yet: they're added.")] string? TradeName = null, string? TradePhone = null, [property: Description("What to do first.")] string? Note = null, [property: Description("What it's expected to cost.")] int CostCents = 0)
{
    public Booking Read() => new() { On = On, From = From ?? "", Until = Until ?? "", TradeId = TradeId ?? "", TradeName = TradeName ?? "", TradePhone = TradePhone ?? "", Note = Note ?? "", CostCents = CostCents };
}

[McpServerToolType]
internal sealed class UpkeepTools(TablinumClient api)
{
    private const string FromList = "From list_upkeep_jobs.";
    private const string How = "Weeks or Months: every so many (repeatCount) from when it was last done. Yearly: the same day every year (month and day). Once: one time, on nextDue. WhenNeeded: never due, done when somebody sees it's wanted.";

    [Rpc("GetOverview")]
    [McpServerTool(Name = "house_overview", Title = "What the house needs", ReadOnly = true, OpenWorld = false)]
    [Description("Today's date, the jobs due that are this person's or anyone's, the next one, warranties ending within 30 days, and what to buy for jobs in the next two weeks.")]
    public async Task<string> Overview(CancellationToken ct) => HouseGuide.Json(await api.OverviewAsync(ct));

    [Rpc("ListJobs")]
    [McpServerTool(Name = "list_upkeep_jobs", Title = "Upkeep jobs", ReadOnly = true, OpenWorld = false)]
    [Description("Upkeep jobs with their steps, whose they are, how often, when they're next due, who's booked to come and what they use: all of them, one thing's, or those on between two days. A booked one is on the day it's booked for, not the day it's due. With all, those with no day too: done once and over, or done only when needed. A round has its rooms and what was said of each so far.")]
    public async Task<string> List([Description("From list_things.")] string? thingId = null, [Description("YYYY-MM-DD.")] string? dueFrom = null, [Description("YYYY-MM-DD.")] string? dueTo = null, bool all = false, CancellationToken ct = default) =>
        HouseGuide.Json("jobs", await api.JobsAsync(ct, thingId, dueFrom, dueTo, all));

    [Rpc("CreateJob")]
    [McpServerTool(Name = "add_upkeep_job", Title = "Add an upkeep job", Destructive = false, OpenWorld = false)]
    [Description("Adds a job: to a thing, to a place, or to the whole house when neither is given, such as pest control. Give a booking when somebody is coming. " + How)]
    public async Task<string> Add([Description("\"Clean the filter\".")] string name, Repeats repeats, [Description("From list_things; leave out when it isn't for a thing.")] string? thingId = null, [Description("Where, when it isn't for a thing: \"Hallway\".")] string? place = null, int repeatCount = 1, int month = 0, int day = 0, string[]? steps = null, int minutes = 0, string? tools = null,
        [Description("From list_household; leave out for anyone.")] string? personId = null, [Description("YYYY-MM-DD; leave out to work it out from today.")] string? nextDue = null, UseInput[]? uses = null, int manualPage = 0, BookingInput? booking = null, [Description("Other things, from list_things, that the same round covers.")] string[]? alsoThingIds = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(Apply(new Job { ThingId = thingId ?? "", Place = place ?? "", Booking = booking?.Read(), Also = Also(alsoThingIds) }, name, repeats, repeatCount, month, day, steps, minutes, tools, personId, nextDue, uses, manualPage), ct));

    [Rpc("GetJob", "UpdateJob")]
    [McpServerTool(Name = "update_upkeep_job", Title = "Change an upkeep job", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a job, or puts it off with another nextDue. Only what's given changes; steps, uses and alsoThingIds are replaced whole. For who's coming and when, use book_upkeep_job. " + How)]
    public async Task<string> Update([Description(FromList)] string jobId, string? name = null, Repeats? repeats = null, int repeatCount = 1, int month = 0, int day = 0, string[]? steps = null, int? minutes = null, string? tools = null,
        [Description("From list_household; empty for anyone.")] string? personId = null, [Description("YYYY-MM-DD.")] string? nextDue = null, UseInput[]? uses = null, int? manualPage = null, string[]? alsoThingIds = null, [Description("For a job that isn't for a thing.")] string? place = null,
        [Description("The job's revision you saw. Refused when somebody has changed it since: look again first.")] string? revision = null, CancellationToken ct = default)
    {
        var job = Apply(await api.JobAsync(jobId, ct), name, repeats, repeatCount, month, day, steps, minutes, tools, personId, nextDue, uses, manualPage);
        if (!string.IsNullOrEmpty(revision)) job.Revision = revision;
        if (alsoThingIds is not null) job.Also = Also(alsoThingIds);
        if (job.ThingId.Length == 0 && place is not null) job.Place = place;
        return HouseGuide.Json(await api.SaveAsync(job, ct));
    }

    [Rpc("DeleteJob"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_upkeep_job", Title = "Delete an upkeep job", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a job. When it was done stays in the history.")]
    public async Task<string> Delete([Description(FromList)] string jobId, CancellationToken ct)
    {
        await api.DeleteJobAsync(jobId, ct);
        return "Deleted.";
    }

    [Rpc("ListJobs")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var job = HouseGuide.Held(call, "jobId", await api.JobsAsync(ct, all: true), j => j.Id);
        return $"Delete the job {AsksFirstAttribute.Named(job.Name)} of {AsksFirstAttribute.Named(Text.For(job))}.";
    }

    [Rpc("GetJob", "BookJob")]
    [McpServerTool(Name = "book_upkeep_job", Title = "Somebody is coming", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Writes down that somebody is booked to do a job, or moves that: all of the booking is replaced. It books nobody: that's for the person to do.")]
    public async Task<string> Book([Description(FromList)] string jobId, BookingInput booking, CancellationToken ct = default) =>
        HouseGuide.Json(await api.BookAsync(new BookJobRequest { Id = jobId, Revision = (await api.JobAsync(jobId, ct)).Revision, Booking = booking.Read() }, ct));

    [Rpc("CancelBooking")]
    [McpServerTool(Name = "cancel_upkeep_booking", Title = "Nobody is coming after all", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Takes the booking off a job, which is then due when it was. It tells nobody: whoever was coming is for the person to call.")]
    public async Task<string> CancelBooking([Description(FromList)] string jobId, CancellationToken ct = default) => HouseGuide.Json(await api.CancelBookingAsync(new CancelBookingRequest { Id = jobId }, ct));

    [Rpc("CheckRoom")]
    [McpServerTool(Name = "check_room", Title = "How a room was on a round", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Says how one room was on a job's round, or takes that back with Unspecified. BatteryChanged uses up its battery; NeedsSomething makes a job for that room, named by note. The last room finishes the job.")]
    public async Task<string> CheckRoom([Description(FromList)] string jobId, [Description("The job's round you saw.")] string round, [Description("From the job's rooms.")] string roomId, RoomSays result, [Description("What it needs.")] string? note = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.CheckRoomAsync(new CheckRoomRequest { Id = jobId, Round = round, RoomId = roomId, Result = (RoomResult)result, Note = note ?? "" }, ct));


    [Rpc("GetJob", "FinishJob")]
    [McpServerTool(Name = "finish_upkeep_job", Title = "A job is done", Destructive = false, OpenWorld = false)]
    [Description("Records that a job was done, uses up its consumables and sets when it's next due. Only when the person says it's been done.")]
    public async Task<string> Finish([Description(FromList)] string jobId, [Description("The job's round you saw, so it isn't finished twice.")] string round, [Description("YYYY-MM-DD; leave out for today.")] string? doneOn = null,
        [Description("From list_household, when it wasn't the person asking.")] string? personId = null, [Description("From list_trades, when a trade did it.")] string? tradeId = null, string? note = null, int costCents = 0, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(round)) throw new McpException("Give the job's round from list_upkeep_jobs.");
        return HouseGuide.Json(await api.FinishAsync(new FinishJobRequest { Id = (await api.JobAsync(jobId, ct)).Id, Round = round, DoneOn = doneOn ?? "", PersonId = personId ?? "", TradeId = tradeId ?? "", Note = note ?? "", CostCents = costCents }, ct));
    }

    [Rpc("ListWork")]
    [McpServerTool(Name = "list_house_work", Title = "What was done", ReadOnly = true, OpenWorld = false)]
    [Description("Jobs finished and repairs, newest first, with who did them, notes and costs: everything, or one thing's, job's or trade's.")]
    public async Task<string> Work(string? thingId = null, string? jobId = null, string? tradeId = null, [Description("Up to 200.")] int limit = 50, CancellationToken ct = default) =>
        HouseGuide.Json("work", await api.WorkAsync(ct, thingId, jobId, tradeId, limit));

    [Rpc("RecordWork")]
    [McpServerTool(Name = "record_house_work", Title = "Record a repair", Destructive = false, OpenWorld = false)]
    [Description("Records something done that isn't one of the jobs, such as a repair: to a thing, a place, or the whole house when neither is given.")]
    public async Task<string> Record([Description("\"Replaced the thermostat\".")] string what, [Description("From list_things.")] string? thingId = null, [Description("Where, when it wasn't to a thing.")] string? place = null, string? doneOn = null, string? personId = null, string? tradeId = null, string? note = null, int costCents = 0,
        [Description("A new UUID for this record. Send the same one when trying again, and it's recorded once.")] string? id = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.RecordAsync(new Work { Id = id ?? "", ThingId = thingId ?? "", Place = place ?? "", What = what, DoneOn = doneOn ?? "", PersonId = personId ?? "", TradeId = tradeId ?? "", Note = note ?? "", CostCents = costCents }, ct));

    [Rpc("DeleteWork"), AsksFirst(Says = nameof(SaysUndo))]
    [McpServerTool(Name = "undo_work", Title = "Take a record back", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Takes back a record of something done: what it used is put back, and so is the date the job was due.")]
    public async Task<string> Undo([Description("From list_house_work.")] string workId, CancellationToken ct)
    {
        await api.DeleteWorkAsync(workId, ct);
        return "Taken back.";
    }

    [Rpc("ListWork")]
    private async Task<string?> SaysUndo(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var work = HouseGuide.Held(call, "workId", await api.WorkAsync(ct, limit: 200), w => w.Id);
        return $"Delete the record that {AsksFirstAttribute.Named(work.What)} was done to {AsksFirstAttribute.Named(Text.For(work))} on {work.DoneOn}.";
    }

    [Rpc("ListPeople")]
    [McpServerTool(Name = "list_household", Title = "Who jobs can go to", ReadOnly = true, OpenWorld = false)]
    [Description("The people in the household, for whose job something is and who did it.")]
    public async Task<string> People(CancellationToken ct) => HouseGuide.Json("people", await api.PeopleAsync(ct));

    private static OtherThings? Also(string[]? ids) => ids is null ? null : new() { Things = { ids.Select(i => new OtherThing { ThingId = i }) } };

    private static Job Apply(Job job, string? name, Repeats? repeats, int count, int month, int day, string[]? steps, int? minutes, string? tools, string? person, string? nextDue, UseInput[]? uses, int? page)
    {
        job.Name = name ?? job.Name;
        if (repeats is { } r) job.Schedule = r == Repeats.Once ? new Schedule { Once = new Once() } : r == Repeats.WhenNeeded ? new Schedule { WhenNeeded = new WhenNeeded() } : r == Repeats.Yearly ? new Schedule { Yearly = new Yearly { Month = month, Day = day } } : new Schedule { Every = new Every { Count = count, Unit = r == Repeats.Weeks ? Unit.Weeks : Unit.Months } };
        if (steps is not null) { job.Steps.Clear(); job.Steps.AddRange(steps); }
        job.Minutes = minutes ?? job.Minutes;
        job.Tools = tools ?? job.Tools;
        job.PersonId = person ?? job.PersonId;
        job.NextDue = nextDue ?? job.NextDue;
        job.ManualPage = page ?? job.ManualPage;
        if (uses is not null) { job.Uses.Clear(); job.Uses.AddRange(uses.Select(u => new Use { ConsumableId = u.ConsumableId, Amount = u.Amount })); }
        return job;
    }
}
