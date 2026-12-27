using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Tablinum.Contracts.Things.V1;
using Tablinum.Web;

namespace Tablinum.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<Sort>))]
public enum Sort { Appliance = 1, PartOfTheHouse, Outdoors, Tool, Furniture, Vehicle, Other }

[McpServerToolType]
internal sealed class ThingTools(TablinumClient api)
{
    private const string FromList = "From list_things.";

    [Rpc("ListThings")]
    [McpServerTool(Name = "list_things", Title = "Things in the house", ReadOnly = true, OpenWorld = false)]
    [Description("Every thing in the house with its place, make, model, serial number, when and where it was bought, and the last day of its warranty.")]
    public async Task<string> List(CancellationToken ct) => HouseGuide.Json("things", await api.ThingsAsync(ct));

    [Rpc("GetThing", "ListJobs", "ListWork")]
    [McpServerTool(Name = "get_thing", Title = "One thing", ReadOnly = true, OpenWorld = false)]
    [Description("One thing with the papers kept for it (names only), its upkeep jobs and what was done to it lately.")]
    public async Task<string> Get([Description(FromList)] string thingId, CancellationToken ct)
    {
        var thing = await api.ThingAsync(thingId, ct);
        return $"{{\"thing\":{HouseGuide.Json(thing)},\"upkeep\":{HouseGuide.Json("jobs", await api.JobsAsync(ct, thing.Id))},\"done\":{HouseGuide.Json("work", await api.WorkAsync(ct, thing.Id, limit: 20))}}}";
    }

    [Rpc("ListPapers")]
    [McpServerTool(Name = "list_papers", Title = "Papers", ReadOnly = true, OpenWorld = false)]
    [Description("Every manual, receipt, warranty and photo kept, and which thing it belongs to. What's in them can only be opened in Foyer.")]
    public async Task<string> Papers(CancellationToken ct) => HouseGuide.Json("papers", await api.PapersAsync(ct));

    [Rpc("CreateThing")]
    [McpServerTool(Name = "add_thing", Title = "Add a thing", Destructive = false, OpenWorld = false)]
    [Description("Adds a thing in the house. It needn't be an object: the gutters or the lawn count. Look with list_things first, so nothing is there twice.")]
    public async Task<string> Add(string name, Sort kind = Sort.Other, [Description("The room or place, spelled as list_things has it.")] string? place = null, string? make = null, string? model = null, string? serial = null,
        [Description("YYYY-MM-DD.")] string? boughtOn = null, string? boughtFrom = null, [Description("The last day it's covered, YYYY-MM-DD.")] string? warrantyUntil = null, string? notes = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(Apply(new Thing(), name, kind, place, make, model, serial, boughtOn, boughtFrom, warrantyUntil, notes), ct));

    [Rpc("GetThing", "UpdateThing")]
    [McpServerTool(Name = "update_thing", Title = "Change a thing", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes what's said of a thing. Only what's given changes; an empty text clears it.")]
    public async Task<string> Update([Description(FromList)] string thingId, string? name = null, Sort? kind = null, string? place = null, string? make = null, string? model = null, string? serial = null,
        string? boughtOn = null, string? boughtFrom = null, string? warrantyUntil = null, string? notes = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(Apply(await api.ThingAsync(thingId, ct), name, kind, place, make, model, serial, boughtOn, boughtFrom, warrantyUntil, notes), ct));

    [Rpc("DeleteThing"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_thing", Title = "Delete a thing", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a thing with its papers, its upkeep and its history. It can't be undone.")]
    public async Task<string> Delete([Description(FromList)] string thingId, CancellationToken ct)
    {
        await api.DeleteThingAsync(thingId, ct);
        return "Deleted.";
    }

    [Rpc("ListThings")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete {AsksFirstAttribute.Named(HouseGuide.Held(call, "thingId", await api.ThingsAsync(ct), t => t.Id).Name)} with its papers, its upkeep and its history.";

    [Rpc("DeletePaper"), AsksFirst(Says = nameof(SaysDeletePaper))]
    [McpServerTool(Name = "delete_paper", Title = "Delete a paper", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a manual, receipt or other paper and its file. It can't be undone.")]
    public async Task<string> DeletePaper([Description("From list_papers.")] string paperId, CancellationToken ct)
    {
        await api.DeletePaperAsync(paperId, ct);
        return "Deleted.";
    }

    [Rpc("ListPapers")]
    private async Task<string?> SaysDeletePaper(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var paper = HouseGuide.Held(call, "paperId", await api.PapersAsync(ct), p => p.Id);
        return $"Delete the paper {AsksFirstAttribute.Named(paper.Name)} of {AsksFirstAttribute.Named(paper.ThingName)}.";
    }

    private static Thing Apply(Thing thing, string? name, Sort? kind, string? place, string? make, string? model, string? serial, string? boughtOn, string? boughtFrom, string? warrantyUntil, string? notes)
    {
        thing.Name = name ?? thing.Name;
        if (kind is { } k) thing.Kind = (ThingKind)k;
        thing.Place = place ?? thing.Place;
        thing.Make = make ?? thing.Make;
        thing.Model = model ?? thing.Model;
        thing.Serial = serial ?? thing.Serial;
        thing.BoughtOn = boughtOn ?? thing.BoughtOn;
        thing.BoughtFrom = boughtFrom ?? thing.BoughtFrom;
        thing.WarrantyUntil = warrantyUntil ?? thing.WarrantyUntil;
        thing.Notes = notes ?? thing.Notes;
        return thing;
    }
}
