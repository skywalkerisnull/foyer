using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Web;

namespace Tablinum.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<Repeats>))]
public enum Repeats { Weeks, Months, Yearly }

/// <summary>A consumable a job uses.</summary>
public sealed record UseInput([property: Description("From list_consumables.")] string ConsumableId, int Amount = 1);

[McpServerToolType]
internal sealed class UpkeepTools(TablinumClient api)
{
    private const string FromList = "From list_upkeep_jobs.";
    private const string How = "Weeks or Months: every so many (repeatCount) from when it was last done. Yearly: the same day every year (month and day).";

    [Rpc("GetOverview")]
    [McpServerTool(Name = "house_overview", Title = "What the house needs", ReadOnly = true, OpenWorld = false)]
    [Description("Today's date, the jobs due that are this person's or anyone's, the next one, warranties ending within 30 days, and what to buy for jobs in the next two weeks.")]
    public async Task<string> Overview(CancellationToken ct) => HouseGuide.Json(await api.OverviewAsync(ct));

    [Rpc("ListJobs")]
    [McpServerTool(Name = "list_upkeep_jobs", Title = "Upkeep jobs", ReadOnly = true, OpenWorld = false)]
    [Description("Upkeep jobs with their steps, whose they are, how often, when they're next due and what they use: all of them, one thing's, or those due between two days.")]
    public async Task<string> List([Description("From list_things.")] string? thingId = null, [Description("YYYY-MM-DD.")] string? dueFrom = null, [Description("YYYY-MM-DD.")] string? dueTo = null, CancellationToken ct = default) =>
        HouseGuide.Json("jobs", await api.JobsAsync(ct, thingId, dueFrom, dueTo));

    [Rpc("CreateJob")]
    [McpServerTool(Name = "add_upkeep_job", Title = "Add an upkeep job", Destructive = false, OpenWorld = false)]
    [Description("Adds a job to a thing. " + How)]
    public async Task<string> Add([Description("From list_things.")] string thingId, [Description("\"Clean the filter\".")] string name, Repeats repeats, int repeatCount = 1, int month = 0, int day = 0, string[]? steps = null, int minutes = 0, string? tools = null,
        [Description("From list_household; leave out for anyone.")] string? personId = null, [Description("YYYY-MM-DD; leave out to work it out from today.")] string? nextDue = null, UseInput[]? uses = null, int manualPage = 0, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(Apply(new Job { ThingId = thingId }, name, repeats, repeatCount, month, day, steps, minutes, tools, personId, nextDue, uses, manualPage), ct));

    [Rpc("GetJob", "UpdateJob")]
    [McpServerTool(Name = "update_upkeep_job", Title = "Change an upkeep job", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a job, or puts it off with another nextDue. Only what's given changes; steps and uses are replaced whole. " + How)]
    public async Task<string> Update([Description(FromList)] string jobId, string? name = null, Repeats? repeats = null, int repeatCount = 1, int month = 0, int day = 0, string[]? steps = null, int? minutes = null, string? tools = null,
        [Description("From list_household; empty for anyone.")] string? personId = null, [Description("YYYY-MM-DD.")] string? nextDue = null, UseInput[]? uses = null, int? manualPage = null,
        [Description("The job's revision you saw. Refused when somebody has changed it since: look again first.")] string? revision = null, CancellationToken ct = default)
    {
        var job = Apply(await api.JobAsync(jobId, ct), name, repeats, repeatCount, month, day, steps, minutes, tools, personId, nextDue, uses, manualPage);
        if (!string.IsNullOrEmpty(revision)) job.Revision = revision;
        return HouseGuide.Json(await api.SaveAsync(job, ct));
    }

    [Rpc("DeleteJob"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_upkeep_job", Title = "Delete an upkeep job", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a job. When it was done stays in the thing's history.")]
    public async Task<string> Delete([Description(FromList)] string jobId, CancellationToken ct)
    {
        await api.DeleteJobAsync(jobId, ct);
        return "Deleted.";
    }

    [Rpc("ListJobs")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var job = HouseGuide.Held(call, "jobId", await api.JobsAsync(ct), j => j.Id);
        return $"Delete the job {AsksFirstAttribute.Named(job.Name)} of {AsksFirstAttribute.Named(job.ThingName)}.";
    }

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
    [Description("Records something done to a thing that isn't one of its jobs, such as a repair.")]
    public async Task<string> Record([Description("From list_things.")] string thingId, [Description("\"Replaced the thermostat\".")] string what, string? doneOn = null, string? personId = null, string? tradeId = null, string? note = null, int costCents = 0,
        [Description("A new UUID for this record. Send the same one when trying again, and it's recorded once.")] string? id = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.RecordAsync(new Work { Id = id ?? "", ThingId = thingId, What = what, DoneOn = doneOn ?? "", PersonId = personId ?? "", TradeId = tradeId ?? "", Note = note ?? "", CostCents = costCents }, ct));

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
        return $"Delete the record that {AsksFirstAttribute.Named(work.What)} was done to {AsksFirstAttribute.Named(work.ThingName)} on {work.DoneOn}.";
    }

    [Rpc("ListPeople")]
    [McpServerTool(Name = "list_household", Title = "Who jobs can go to", ReadOnly = true, OpenWorld = false)]
    [Description("The people in the household, for whose job something is and who did it.")]
    public async Task<string> People(CancellationToken ct) => HouseGuide.Json("people", await api.PeopleAsync(ct));

    private static Job Apply(Job job, string? name, Repeats? repeats, int count, int month, int day, string[]? steps, int? minutes, string? tools, string? person, string? nextDue, UseInput[]? uses, int? page)
    {
        job.Name = name ?? job.Name;
        if (repeats is { } r) job.Schedule = r == Repeats.Yearly ? new Schedule { Yearly = new Yearly { Month = month, Day = day } } : new Schedule { Every = new Every { Count = count, Unit = r == Repeats.Weeks ? Unit.Weeks : Unit.Months } };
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
