using System.ComponentModel;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>The garden's map for assistants.</summary>
[McpServerToolType]
internal sealed class MapTools(PotagerClient api)
{
    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("GetGarden")]
    [McpServerTool(Name = "get_garden_map", Title = "The garden's map", ReadOnly = true, OpenWorld = false), Description("The garden's size and which way it faces, every bed with where it is on the map and what it needs today, the weather in a line, and the change last_move that undo_map_change would undo. All in centimetres from the map's top left corner.")]
    public async Task<string> Map([Description("A day before today, YYYY-MM-DD, for what was in the ground then. Leave out for today.")] string? on = null, CancellationToken ct = default) => Of(await api.GardenOnAsync(on ?? "", ct));

    [Rpc("GetGarden", "SetGarden")]
    [McpServerTool(Name = "set_garden_size", Title = "Say how big the garden is", Destructive = true, Idempotent = true, OpenWorld = false), Description("Says how big the garden's map is. Only what's given changes. Never guess a size.")]
    public async Task<string> SetSize([Description("Across the map, 100 to 20000.")] int? widthCm = null, [Description("Down the map, 100 to 20000.")] int? lengthCm = null, [Description("The compass bearing of the map's top: 0 when north is up, 90 when east is.")] int? northDeg = null, CancellationToken ct = default)
    {
        var garden = (await api.GardenAsync(ct)).Garden?.Clone() ?? new();
        (garden.WidthCm, garden.LengthCm, garden.NorthDeg) = (widthCm ?? garden.WidthCm, lengthCm ?? garden.LengthCm, northDeg ?? garden.NorthDeg);
        return Of(await api.SetGardenAsync(garden, ct));
    }

    [Rpc("PlaceBed", "GetGarden")]
    [McpServerTool(Name = "place_bed", Title = "Put a bed on the map", Destructive = true, Idempotent = true, OpenWorld = false), Description("Puts a bed on the map, or moves, turns or measures it, or takes it off. Only what's given changes. undo_map_change undoes it.")]
    public async Task<string> Place([Description("From get_garden_map.")] string bedId, [Description("Its middle, across from the left.")] int? xCm = null, [Description("Its middle, down from the top.")] int? yCm = null, [Description("Clockwise, 0 to 345 in steps of 15.")] int? turnDeg = null,
        [Description("10 to 5000, before it's turned. A round one's is its diameter.")] int? widthCm = null, [Description("10 to 5000.")] int? lengthCm = null, bool? round = null, bool takeOff = false, CancellationToken ct = default)
    {
        var bed = GardenTools.Find((await api.GardenAsync(ct)).Beds, b => b.Id, bedId, "get_garden_map");
        var at = takeOff || (bed.Placement is null && xCm is null && yCm is null) ? null : new Placement { XCm = xCm ?? bed.Placement?.XCm ?? -1, YCm = yCm ?? bed.Placement?.YCm ?? -1, TurnDeg = turnDeg ?? bed.Placement?.TurnDeg ?? 0 };
        return Of(await api.PlaceAsync(new() { Id = bedId, Shape = round is not { } r ? BedShape.Unspecified : r ? BedShape.Round : BedShape.Rectangle, WidthCm = widthCm ?? 0, LengthCm = lengthCm ?? 0, Placement = at, Revision = bed.Revision }, ct));
    }

    [Rpc("UndoMove")]
    [McpServerTool(Name = "undo_map_change", Title = "Undo a change to the map", Destructive = true, Idempotent = true, OpenWorld = false), Description("Undoes the last change this person made to the map, last_move from get_garden_map, or one made with place_bed, by its move_id. Refused when the bed has been changed since. Undoing a bed that was just added removes it.")]
    public async Task<string> Undo(string moveId, CancellationToken ct) => Of(await api.UndoMoveAsync(moveId, ct));
}
