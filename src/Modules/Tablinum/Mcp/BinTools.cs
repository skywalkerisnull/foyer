using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Tablinum.Contracts.Bins.V1;
using Tablinum.Web;

namespace Tablinum.Mcp;

/// <summary>The household's bins, the days they're collected, and putting them out.</summary>
[McpServerToolType]
internal sealed class BinTools(BinClient api)
{
    private const string FromList = "From list_bins.", ADay = "YYYY-MM-DD.", OfAll = "From list_bins. Leave out for every bin.";

    [Rpc("ListBins")]
    [McpServerTool(Name = "list_bins", Title = "Bins", ReadOnly = true, OpenWorld = false)]
    [Description("The household's bins: name, what's collected in each, what goes in and what doesn't, lid colour, how many, when each is collected and the next day it is.")]
    public async Task<string> List(CancellationToken ct) => HouseGuide.Json("bins", await api.BinsAsync(ct));

    [Rpc("ListBinDays")]
    [McpServerTool(Name = "list_bin_days", Title = "Which bins, when", ReadOnly = true, OpenWorld = false)]
    [Description("The days bins are collected and which: 'names' go out, 'ifFull' only when they're full. 'outOn' is the evening they're put out, 'personName' whose turn it is, 'out' whether somebody has. 'off' has days with no collection.")]
    public async Task<string> Days([Description(ADay + " Today when left out.")] string? firstDay = null, [Description(ADay + " Three weeks on when left out; 100 days at most.")] string? lastDay = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.DaysAsync(ct, firstDay ?? "", lastDay ?? ""));

    [Rpc("PreviewBins")]
    [McpServerTool(Name = "check_bin_schedule", Title = "Check a bin's days", ReadOnly = true, OpenWorld = false)]
    [Description("The next six weeks of a bin collected every so many weeks, without saving anything. Show them to the person before add_bin.")]
    public async Task<string> Check(string name, [Description("2 is every second week.")] int everyWeeks = 1, [Description(Known)] string? knownDay = null, [Description(OnDay)] DayOfWeek? weekday = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.PreviewAsync([new Bin { Name = name, Lid = BinColours.Lids[0].Value, Schedule = Every(everyWeeks, knownDay, weekday) }], ct));

    [Rpc("CreateBin")]
    [McpServerTool(Name = "add_bin", Title = "Add a bin", Destructive = false, OpenWorld = false)]
    [Description("Adds a bin. Say how often with everyWeeks, or give weekdays or dates instead.")]
    public async Task<string> Add([Description("What they call it: \"Red\".")] string name, [Description("Its lid, as #d5224f. Usual ones: red #d5224f, yellow #f2be22, green #27b981.")] string lidColour, [Description("\"General waste\".")] string? holds = null, int count = 1,
        int everyWeeks = 1, [Description(Known)] string? knownDay = null, [Description(OnDay)] DayOfWeek? weekday = null, [Description("Instead of everyWeeks: each of these, every week.")] DayOfWeek[]? weekdays = null, [Description("Instead of everyWeeks: only these days, YYYY-MM-DD.")] string[]? dates = null,
        [Description("What goes in.")] string[]? yes = null, [Description("What doesn't.")] string[]? no = null, [Description("It takes what's cut and weeded in the garden.")] bool gardenWaste = false, bool onlyIfFull = false, [Description("As #2b2e30. Left out, the usual green.")] string? bodyColour = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(new Bin { Name = name, Lid = lidColour, Holds = holds ?? "", Count = count, Body = bodyColour ?? "", Yes = { yes ?? [] }, No = { no ?? [] }, GardenWaste = gardenWaste, OnlyIfFull = onlyIfFull, Schedule = When(weekdays, dates) ?? Every(everyWeeks, knownDay, weekday) }, true, ct));

    [Rpc("ListBins", "UpdateBin")]
    [McpServerTool(Name = "update_bin", Title = "Change a bin", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a bin. Only what's given changes. Any of everyWeeks, knownDay and weekday changes how often; weekdays or dates replaces it.")]
    public async Task<string> Update([Description(FromList)] string binId, string? name = null, string? lidColour = null, string? holds = null, int? count = null, int? everyWeeks = null, [Description(Known)] string? knownDay = null, DayOfWeek? weekday = null,
        DayOfWeek[]? weekdays = null, string[]? dates = null, [Description("All of what goes in.")] string[]? yes = null, [Description("All of what doesn't.")] string[]? no = null, bool? gardenWaste = null, bool? onlyIfFull = null, [Description("Empty for the usual green.")] string? bodyColour = null, CancellationToken ct = default)
    {
        var one = HouseGuide.Find("binId", binId, await api.BinsAsync(ct), b => b.Id);
        (one.Name, one.Lid, one.Holds, one.Count, one.Body) = (name ?? one.Name, lidColour ?? one.Lid, holds ?? one.Holds, count ?? one.Count, bodyColour ?? one.Body);
        (one.GardenWaste, one.OnlyIfFull) = (gardenWaste ?? one.GardenWaste, onlyIfFull ?? one.OnlyIfFull);
        if (yes is not null) { one.Yes.Clear(); one.Yes.AddRange(yes); }
        if (no is not null) { one.No.Clear(); one.No.AddRange(no); }
        if (When(weekdays, dates) is { } other) one.Schedule = other;
        else if (everyWeeks is not null || knownDay is not null || weekday is not null)
        {
            var was = one.Schedule.Every ?? new EveryWeeks { Weeks = 1 };
            one.Schedule = new() { Every = new() { Weeks = everyWeeks ?? was.Weeks, Known = knownDay ?? was.Known, Day = weekday is null ? was.Day : Bins.BinGrpcService.Say(weekday) } };
        }

        return HouseGuide.Json(await api.SaveAsync(one, false, ct));
    }

    [Rpc("DeleteBin"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_bin", Title = "Remove a bin", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Removes a bin and the changes made to its days. To stop it for a while, use pause_bins.")]
    public async Task<string> Delete([Description(FromList)] string binId, CancellationToken ct)
    {
        await api.DeleteAsync(binId, ct);
        return "Removed.";
    }

    [Rpc("ListBins")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove the bin {AsksFirstAttribute.Named(HouseGuide.Held(call, "binId", await api.BinsAsync(ct), b => b.Id).Name)}.";

    [Rpc("MoveBinDay")]
    [McpServerTool(Name = "move_bin_day", Title = "Move a collection", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Moves one day's collection to another day, or says it isn't collected: a public holiday, a strike. That time only.")]
    public async Task<string> Move([Description("The day it would be. " + ADay)] string day, [Description("The day instead, 14 days away at most. Leave out when it isn't collected at all.")] string? toDay = null, [Description(OfAll)] string? binId = null,
        [Description("The rest of that week's collections move as far too.")] bool restOfWeek = false, CancellationToken ct = default)
    {
        await api.MoveAsync(new() { Day = day, ToDay = toDay ?? "", BinId = binId ?? "", RestOfWeek = restOfWeek }, ct);
        return "Done.";
    }

    [Rpc("RestoreBinDay")]
    [McpServerTool(Name = "restore_bin_day", Title = "Put a collection back", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Takes back move_bin_day for a day.")]
    public async Task<string> Restore([Description("The day it would have been, or was moved to. " + ADay)] string day, CancellationToken ct)
    {
        await api.RestoreAsync(day, ct);
        return "Done.";
    }

    [Rpc("SetBinHoliday")]
    [McpServerTool(Name = "set_bin_holiday", Title = "A public holiday", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Says a day is a public holiday, and collections then move as the household's setting says. Refused where holidays change nothing.")]
    public async Task<string> Holiday([Description(ADay)] string day, [Description("False when it isn't one after all.")] bool isHoliday = true, CancellationToken ct = default)
    {
        await api.HolidayAsync(day, !isHoliday, ct);
        return "Done.";
    }

    [Rpc("PauseBins")]
    [McpServerTool(Name = "pause_bins", Title = "Stop bins for a while", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("No collections from the first day to the last, as when the household is away.")]
    public async Task<string> Pause([Description(ADay + " Today when left out.")] string? firstDay = null, [Description(ADay + " Until resume_bins when left out.")] string? lastDay = null, [Description(OfAll)] string? binId = null, CancellationToken ct = default)
    {
        await api.PauseAsync(new() { BinId = binId ?? "", FromDay = firstDay ?? "", UntilDay = lastDay ?? "" }, ct);
        return "Done.";
    }

    [Rpc("ResumeBins")]
    [McpServerTool(Name = "resume_bins", Title = "Start bins again", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Takes back pause_bins.")]
    public async Task<string> Resume([Description(OfAll)] string? binId = null, CancellationToken ct = default)
    {
        await api.ResumeAsync(binId ?? "", ct);
        return "Done.";
    }

    [Rpc("PutBinsOut")]
    [McpServerTool(Name = "bins_are_out", Title = "The bins are out", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Says the bins for a day are out, for everybody: nobody is reminded after that. Only when the person says they've done it.")]
    public async Task<string> Out([Description("The day they're collected, from list_bin_days.")] string day, [Description("False when they aren't after all.")] bool areOut = true, CancellationToken ct = default)
    {
        await api.OutAsync(day, !areOut, ct);
        return "Done.";
    }

    [Rpc("BringBinsIn")]
    [McpServerTool(Name = "bins_are_in", Title = "The bins are in", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Says the bins of a day have been brought in. Only when the person says so.")]
    public async Task<string> In([Description("The day they were collected.")] string day, [Description("False when they aren't after all.")] bool areIn = true, CancellationToken ct = default)
    {
        await api.InAsync(day, !areIn, ct);
        return "Done.";
    }

    [Rpc("GetBinTurns")]
    [McpServerTool(Name = "get_bin_turns", Title = "Whose turn it is", ReadOnly = true, OpenWorld = false)]
    [Description("Who puts the bins out, a week each, this week's first. One is always them, and nobody is anyone.")]
    public async Task<string> Turns(CancellationToken ct) => HouseGuide.Json(await api.TurnsAsync(ct));

    [Rpc("UpdateBinTurns")]
    [McpServerTool(Name = "set_bin_turns", Title = "Change whose turn it is", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Replaces who puts the bins out: a week each in this order, the first this week.")]
    public async Task<string> SetTurns([Description("From get_bin_turns or list_household. Empty for anyone.")] string[] personIds, CancellationToken ct) => HouseGuide.Json(await api.SaveTurnsAsync(personIds, ct));

    private const string Known = "Any day of a week it was or will be collected in, YYYY-MM-DD. Needed unless it's every week.", OnDay = "Left out, the household's usual day.";

    private static BinSchedule Every(int weeks, string? known, DayOfWeek? day) => new() { Every = new() { Weeks = weeks, Known = known ?? "", Day = Bins.BinGrpcService.Say(day) } };

    private static BinSchedule? When(DayOfWeek[]? weekdays, string[]? dates) => weekdays is { Length: > 0 } && dates is { Length: > 0 } ? throw new McpException("Give weekdays or dates, not both.")
        : weekdays is { Length: > 0 } ? new() { Weekdays = new() { Days = { weekdays.Select(d => Bins.BinGrpcService.Say(d)) } } } : dates is { Length: > 0 } ? new() { Dates = new() { Days = { dates } } } : null;
}
