using System.ComponentModel;
using System.Text.Json;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>The garden's map for assistants.</summary>
[McpServerToolType]
internal sealed class MapTools(PotagerClient api, IFeatures features)
{
    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    public enum ShadeOn { Off = 1, Today, Midwinter }

    [Rpc("GetGarden")]
    [McpServerTool(Name = "get_garden_map", Title = "The garden's map", ReadOnly = true, OpenWorld = false), Description("The garden's areas with their sizes and which way each faces, every bed with where it is on the map and what it needs today, what there is to climb and the shade it throws at midday, the weather in a line, and the change last_move that undo_map_change would undo. All in centimetres from its area's top left corner.")]
    public async Task<string> Map([Description("A day before today, YYYY-MM-DD, for what was in the ground then. Leave out for today.")] string? on = null, [Description("Which day's shade. Leave out for the home's own choice.")] ShadeOn? shade = null, CancellationToken ct = default)
    {
        // The Garden tab reads the same for its list, so the method itself goes on answering.
        if (!features.On(Switches.Map)) throw new ApiValidationException(Switches.Says(Switches.Map) + " list_beds has the beds.", new Dictionary<string, string>());
        return Of(await api.GardenOnAsync(on ?? "", ct, (ShadeDay)(shade ?? 0)));
    }

    [Rpc("CreateArea")]
    [McpServerTool(Name = "add_area", Title = "Add an area", Destructive = false, OpenWorld = false), Description("Adds an area of the garden with a map of its own: a back yard, a patio. One is all most gardens need. Never guess a size.")]
    public async Task<string> AddArea([Description("\"Back yard\".")] string name, [Description("Across the map, 100 to 20000.")] int widthCm, [Description("Down the map, 100 to 20000.")] int lengthCm, [Description("The compass bearing of the map's top: 0 when north is up, 90 when east is.")] int northDeg = 0, CancellationToken ct = default) =>
        Of(await api.SaveAreaAsync(new() { Name = name, WidthCm = widthCm, LengthCm = lengthCm, NorthDeg = northDeg }, ct));

    [Rpc("GetGarden", "UpdateArea")]
    [McpServerTool(Name = "change_area", Title = "Change an area", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes an area's name, size or north. Only what's given changes, and nothing on its map moves. Never guess a size.")]
    public async Task<string> ChangeArea([Description("From get_garden_map.")] string areaId, string? name = null, [Description("100 to 20000.")] int? widthCm = null, [Description("100 to 20000.")] int? lengthCm = null, [Description("The compass bearing of the map's top.")] int? northDeg = null, CancellationToken ct = default)
    {
        var area = GardenTools.Find((await api.GardenAsync(ct)).Areas, a => a.Id, areaId, "get_garden_map");
        (area.Name, area.WidthCm, area.LengthCm, area.NorthDeg) = (name ?? area.Name, widthCm ?? area.WidthCm, lengthCm ?? area.LengthCm, northDeg ?? area.NorthDeg);
        return Of(await api.SaveAreaAsync(area, ct));
    }

    [Rpc("DeleteArea"), AsksFirst(Says = nameof(SaysRemoveArea))]
    [McpServerTool(Name = "remove_area", Title = "Remove an area", Destructive = true, OpenWorld = false), Description("Removes an area with nothing on its map. Its beds have to be moved to another area, or taken off the map, first.")]
    public async Task<string> RemoveArea([Description("From get_garden_map.")] string areaId, CancellationToken ct)
    {
        await api.RemoveAreaAsync(areaId, ct);
        return "Removed.";
    }

    [Rpc("GetGarden")]
    private async Task<string?> SaysRemoveArea(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove the area {AsksFirstAttribute.Named(GardenTools.Held(call, "areaId", (await api.GardenAsync(ct)).Areas, a => a.Id).Name)} from the garden.";

    [Rpc("CopyBed")]
    [McpServerTool(Name = "copy_bed", Title = "Add more beds like one", Destructive = false, OpenWorld = false), Description("Adds more beds like one that's there: its kind, size, turn and reminders, with the next numbers in its name, beside it on the map. Nothing planted is copied. undo_map_change undoes each.")]
    public async Task<string> Copy([Description("From get_garden_map.")] string bedId, [Description("How many more, 1 to 20.")] int count = 1, CancellationToken ct = default) => Of(new CopyBedResponse { Beds = { await api.CopyBedAsync(new() { Id = bedId, Count = count }, ct) } });

    [Rpc("PlaceBed", "GetGarden")]
    [McpServerTool(Name = "place_bed", Title = "Put a bed on the map", Destructive = true, Idempotent = true, OpenWorld = false), Description("Puts a bed on the map, or moves, turns or measures it, moves it to another area, or takes it off. Only what's given changes. undo_map_change undoes it.")]
    public async Task<string> Place([Description("From get_garden_map.")] string bedId, [Description("Its middle, across from the left.")] int? xCm = null, [Description("Its middle, down from the top.")] int? yCm = null, [Description("Clockwise, 0 to 345 in steps of 15.")] int? turnDeg = null,
        [Description("10 to 5000, before it's turned. A round one's is its diameter.")] int? widthCm = null, [Description("10 to 5000.")] int? lengthCm = null, bool? round = null, [Description("To put it in another area, or the first time when there are several.")] string? areaId = null, bool takeOff = false, CancellationToken ct = default)
    {
        var bed = GardenTools.Find((await api.GardenAsync(ct)).Beds, b => b.Id, bedId, "get_garden_map");
        var at = takeOff || (bed.Placement is null && xCm is null && yCm is null) ? null : new Placement { XCm = xCm ?? bed.Placement?.XCm ?? -1, YCm = yCm ?? bed.Placement?.YCm ?? -1, TurnDeg = turnDeg ?? bed.Placement?.TurnDeg ?? 0, AreaId = areaId ?? bed.Placement?.AreaId ?? "" };
        return Of(await api.PlaceAsync(new() { Id = bedId, Shape = round is not { } r ? BedShape.Unspecified : r ? BedShape.Round : BedShape.Rectangle, WidthCm = widthCm ?? 0, LengthCm = lengthCm ?? 0, Placement = at, Revision = bed.Revision }, ct));
    }

    [Rpc("UndoMove")]
    [McpServerTool(Name = "undo_map_change", Title = "Undo a change to the map", Destructive = true, Idempotent = true, OpenWorld = false), Description("Undoes the last change this person made to the map, last_move from get_garden_map, or one made with place_bed, by its move_id. Refused when the bed has been changed since. Undoing a bed that was just added removes it.")]
    public async Task<string> Undo(string moveId, CancellationToken ct) => Of(await api.UndoMoveAsync(moveId, ct));
}
