using System.ComponentModel;
using System.Text.Json;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>The home's own garden chores, for assistants.</summary>
[McpServerToolType]
internal sealed class ChoreTools(PotagerClient api)
{
    private const string FromChores = "From list_garden_chores.", Unit = "days, weeks or months.", Wants = "What the day has to be like: Dry, NotWindy, BeforeRain, AfterRain. It's then offered on the next day that suits by the forecast.",
        Months = "1 to 12: the months it's for. Empty for all year.", Other = "How often in the other months. 0 for not at all.";

    public enum What { Mow = 1, Fertilise, Spray, Trim, Mulch, Weed, Edge, Own }
    public enum Per { Days = 1, Weeks, Months }
    public enum Day { Dry = 1, NotWindy, BeforeRain, AfterRain }

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("ListChores")]
    [McpServerTool(Name = "list_garden_chores", Title = "Garden chores", ReadOnly = true, OpenWorld = false), Description("The chores the family set up themselves: mowing, trimming, feeding the lawn. When each is due and offered, why that's another day, whose it is, any booking, and when it was last done. Pass on keepOff.")]
    public async Task<string> List([Description(GroundTools.FromGrounds)] string? groundId = null, [Description("From list_beds.")] string? bedId = null, [Description("Those that were for once and are over as well.")] bool over = false, CancellationToken ct = default) => Of(await api.ChoresAsync(groundId ?? "", bedId ?? "", over, ct));

    [Rpc("ListChorePeople")]
    [McpServerTool(Name = "list_garden_people", Title = "Who can do chores", ReadOnly = true, OpenWorld = false), Description("The people a garden chore can be given to.")]
    public async Task<string> People(CancellationToken ct) => Of(new ListChorePeopleResponse { People = { await api.ChorePeopleAsync(ct) } });

    [Rpc("CreateChore")]
    [McpServerTool(Name = "add_garden_chore", Title = "Add a garden chore", Destructive = false, OpenWorld = false), Description("Adds a chore. Give everyCount and everyUnit, or once, or neither for one that's done only when it's needed. Ask how often: never suggest how often to spray or feed, or a product or an amount.")]
    public async Task<string> Add(What kind, [Description("In their own words. Needed for Own, and otherwise only when the kind doesn't say it.")] string? name = null, [Description(GroundTools.FromGrounds + " With none of the three, the whole garden.")] string? groundId = null, [Description("From list_beds.")] string? bedId = null, [Description("From get_garden_map.")] string? areaId = null,
        int everyCount = 0, [Description(Unit)] Per? everyUnit = null, [Description(Months)] int[]? months = null, [Description(Other)] int otherwiseCount = 0, [Description(Unit)] Per? otherwiseUnit = null, [Description("Just once, on this day.")] string? once = null, [Description("The first day it's due. Leave out to count from today.")] string? nextDue = null,
        [Description(Wants)] Day[]? daysWanted = null, [Description("From list_garden_people. Leave out for anyone.")] string? personId = null, string[]? steps = null, string? tools = null, string? note = null, [Description("What comes off goes in the garden waste bin.")] bool makesWaste = false,
        [Description("For fertilising: theirs to say.")] string? product = null, [Description("For fertilising: only if they say its pack says so.")] bool waterIn = false, [Description("For spraying, from list_spray_products.")] string? sprayProductId = null, CancellationToken ct = default)
    {
        var chore = new Chore
        {
            Kind = (ChoreKind)kind, Name = name ?? "", About = About(groundId, bedId, areaId), When = When(everyCount, everyUnit, months, otherwiseCount, otherwiseUnit, once), NextDue = nextDue ?? "", DaysWanted = { (daysWanted ?? []).Select(d => (DayWanted)d) }, PersonId = personId ?? "",
            Steps = { steps ?? [] }, Tools = tools ?? "", Note = note ?? "", MakesWaste = makesWaste, Product = product ?? "", WaterIn = waterIn, SprayProductId = sprayProductId ?? "",
        };
        return Of(await api.AddChoreAsync(chore, ct));
    }

    [Rpc("ListChores", "UpdateChore")]
    [McpServerTool(Name = "change_garden_chore", Title = "Change a garden chore", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes a chore. Only what's given changes. To change how often, give all of it: count, unit, months and otherwise, or once, or onlyWhenNeeded.")]
    public async Task<string> Change([Description(FromChores)] string choreId, What? kind = null, string? name = null, [Description(GroundTools.FromGrounds)] string? groundId = null, [Description("From list_beds.")] string? bedId = null, [Description("From get_garden_map.")] string? areaId = null, bool? wholeGarden = null,
        int? everyCount = null, [Description(Unit)] Per? everyUnit = null, [Description(Months)] int[]? months = null, [Description(Other)] int otherwiseCount = 0, [Description(Unit)] Per? otherwiseUnit = null, [Description("Just once, on this day.")] string? once = null, bool onlyWhenNeeded = false, [Description("The day it's next due.")] string? nextDue = null,
        [Description(Wants + " Empty for any day.")] Day[]? daysWanted = null, [Description("From list_garden_people. Empty for anyone.")] string? personId = null, string[]? steps = null, string? tools = null, string? note = null, bool? makesWaste = null, string? product = null, bool? waterIn = null, string? sprayProductId = null, CancellationToken ct = default)
    {
        var chore = (await FindAsync(choreId, ct)).Clone();
        (chore.Kind, chore.Name) = (kind is { } k ? (ChoreKind)k : chore.Kind, name ?? (kind is null ? chore.Name : ""));
        if (wholeGarden == true || (groundId ?? bedId ?? areaId) is not null) chore.About = About(groundId, bedId, areaId);
        if (onlyWhenNeeded || everyCount is not null || once is not null) chore.When = When(everyCount ?? 0, everyUnit, months, otherwiseCount, otherwiseUnit, once);
        if (daysWanted is not null)
        {
            chore.DaysWanted.Clear();
            chore.DaysWanted.AddRange(daysWanted.Select(d => (DayWanted)d));
        }

        if (steps is not null)
        {
            chore.Steps.Clear();
            chore.Steps.AddRange(steps);
        }

        (chore.NextDue, chore.PersonId, chore.Tools, chore.Note) = (nextDue ?? chore.NextDue, personId ?? chore.PersonId, tools ?? chore.Tools, note ?? chore.Note);
        (chore.MakesWaste, chore.Product, chore.WaterIn, chore.SprayProductId) = (makesWaste ?? chore.MakesWaste, product ?? chore.Product, waterIn ?? chore.WaterIn, sprayProductId ?? chore.SprayProductId);
        return Of(await api.SaveChoreAsync(chore, ct));
    }

    [Rpc("DeleteChore"), AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_garden_chore", Title = "Remove a garden chore", Destructive = true, OpenWorld = false), Description("Removes a chore. What was done stays with what it was done to.")]
    public async Task<string> Remove([Description(FromChores)] string choreId, CancellationToken ct)
    {
        await api.RemoveChoreAsync(choreId, ct);
        return "Removed.";
    }

    [Rpc("ListChores")]
    private async Task<string?> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove the chore {AsksFirstAttribute.Named(GardenTools.Held(call, "choreId", (await api.ChoresAsync(over: true, ct: ct)).Chores, c => c.Id).Title)}.";

    [Rpc("FinishChore")]
    [McpServerTool(Name = "finish_garden_chore", Title = "Say a garden chore is done", Destructive = false, Idempotent = true, OpenWorld = false), Description("Says a chore was done. Not for spraying: use record_spray with its choreId.")]
    public async Task<string> Finish([Description(FromChores)] string choreId, [Description("Today or before. Leave out for today.")] string? doneOn = null, [Description("Who did it, from list_garden_people. Leave out for the person asking, or whoever was booked.")] string? personId = null, string? note = null,
        [Description("For fertilising: what they used, in their words.")] string? product = null, [Description("For fertilising: how much they used, in their words. Never suggest one.")] string? amount = null, CancellationToken ct = default) =>
        Of(await api.FinishChoreAsync(new() { Id = choreId, DoneOn = doneOn ?? "", PersonId = personId ?? "", Note = note ?? "", Product = product ?? "", Amount = amount ?? "" }, ct));

    [Rpc("SkipChore")]
    [McpServerTool(Name = "skip_garden_chore", Title = "Skip a garden chore this time", Destructive = false, Idempotent = true, OpenWorld = false), Description("Leaves a chore out this time. The next is counted from the day it was for, or today when that's gone by.")]
    public async Task<string> Skip([Description(FromChores)] string choreId, [Description("Its nextDue as you read it, so sent twice it's skipped once.")] string nextDue, CancellationToken ct) => Of(await api.SkipChoreAsync(choreId, nextDue, ct));

    [Rpc("PutOffChore")]
    [McpServerTool(Name = "put_off_garden_chore", Title = "Put a garden chore off", Destructive = false, Idempotent = true, OpenWorld = false), Description("Puts a chore off to a day, and nothing moves it from there. For one that's only done when it's needed, says when that is.")]
    public async Task<string> PutOff([Description(FromChores)] string choreId, [Description("Today or later.")] string to, CancellationToken ct) => Of(await api.PutOffChoreAsync(choreId, to, ct));

    [Rpc("BookChore")]
    [McpServerTool(Name = "book_garden_chore", Title = "Book someone for a garden chore", Destructive = false, Idempotent = true, OpenWorld = false), Description("Notes that somebody's coming to do a chore, or moves the booking there is. It calls nobody.")]
    public async Task<string> Book([Description(FromChores)] string choreId, string on, [Description("HH:mm.")] string? from = null, [Description("HH:mm.")] string? to = null, string? who = null, string? phone = null, [Description("What to do before they come.")] string? note = null, CancellationToken ct = default) =>
        Of(await api.BookChoreAsync(choreId, new() { On = on, From = from ?? "", To = to ?? "", Who = who ?? "", Phone = phone ?? "", Note = note ?? "" }, ct));

    [Rpc("CancelChoreBooking")]
    [McpServerTool(Name = "cancel_garden_booking", Title = "Cancel a garden booking", Destructive = true, Idempotent = true, OpenWorld = false), Description("Removes a chore's booking here. It tells nobody who was coming.")]
    public async Task<string> Cancel([Description(FromChores)] string choreId, CancellationToken ct) => Of(await api.CancelChoreBookingAsync(choreId, ct));

    [Rpc("ListChoreRecords")]
    [McpServerTool(Name = "list_garden_chores_done", Title = "Garden chores done", ReadOnly = true, OpenWorld = false), Description("When chores were done or skipped, the latest first, with who, and what was put down.")]
    public async Task<string> Records([Description(FromChores)] string? choreId = null, [Description(GroundTools.FromGrounds)] string? groundId = null, [Description("From list_beds.")] string? bedId = null, CancellationToken ct = default) =>
        Of(new ListChoreRecordsResponse { Records = { await api.ChoreRecordsAsync(choreId ?? "", groundId ?? "", bedId ?? "", ct) } });

    [Rpc("DeleteChoreRecord"), AsksFirst(Says = nameof(SaysUndo))]
    [McpServerTool(Name = "undo_garden_chore", Title = "Take back a garden chore", Destructive = true, OpenWorld = false), Description("Takes back that a chore was done or skipped. It's due again as if it never had been.")]
    public async Task<string> Undo([Description("From list_garden_chores_done.")] string recordId, CancellationToken ct)
    {
        await api.RemoveChoreRecordAsync(recordId, ct);
        return "Taken back.";
    }

    [Rpc("ListChoreRecords")]
    private async Task<string?> SaysUndo(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var record = GardenTools.Held(call, "recordId", await api.ChoreRecordsAsync(ct: ct), r => r.Id);
        return $"Take back that {AsksFirstAttribute.Named(record.Title)} was {(record.Skipped ? "skipped" : "done")} on {record.DoneOn}.";
    }

    private async Task<Chore> FindAsync(string id, CancellationToken ct) => GardenTools.Find((await api.ChoresAsync(over: true, ct: ct)).Chores, c => c.Id, id, "list_garden_chores");

    private static ChoreAbout About(string? ground, string? bed, string? area)
    {
        var about = new ChoreAbout();
        if (!string.IsNullOrEmpty(area)) about.AreaId = area;
        if (!string.IsNullOrEmpty(bed)) about.BedId = bed;
        if (!string.IsNullOrEmpty(ground)) about.GroundId = ground;
        return about;
    }

    private static When When(int count, Per? unit, int[]? months, int otherCount, Per? otherUnit, string? once)
    {
        if (!string.IsNullOrEmpty(once)) return new() { Once = once };
        if (count == 0) return new() { WhenWanted = true };
        return new() { Repeat = new() { Every = new() { Count = count, Unit = (EveryUnit)(unit ?? 0) }, Months = { months ?? [] }, Otherwise = otherCount == 0 ? null : new() { Count = otherCount, Unit = (EveryUnit)(otherUnit ?? 0) } } };
    }
}
