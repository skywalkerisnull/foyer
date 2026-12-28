using System.ComponentModel;
using System.Text.Json;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>What there is to climb, for assistants.</summary>
[McpServerToolType]
internal sealed class SupportTools(PotagerClient api)
{
    internal const string FromSupports = "What it climbs, from list_supports.";
    private const string Ends = "Standing by itself: centimetres from its area's top left corner. The same end twice for a teepee.";

    public enum MadeAs { Trellis = 1, Fence, Arch, Stakes, Wall }

    public enum Along { North = 1, East, South, West, Middle }

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("ListSupports")]
    [McpServerTool(Name = "list_supports", Title = "Things to climb", ReadOnly = true, OpenWorld = false), Description("Trellises, fences, arches, stakes and walls: where each is, how high, and what's climbing it.")]
    public async Task<string> List(CancellationToken ct) => Of(new ListSupportsResponse { Supports = { await api.SupportsAsync(ct) } });

    [Rpc("CreateSupport")]
    [McpServerTool(Name = "add_support", Title = "Add something to climb", Destructive = false, OpenWorld = false), Description("Adds a trellis or the like: along an edge of a bed, or standing by itself between two points of an area. Never guess a size.")]
    public async Task<string> Add(MadeAs kind, [Description("10 to 600.")] int heightCm, [Description("The bed it's on, from list_beds.")] string? bedId = null, [Description("Which edge of the bed. Only the middle, for a round one or one that isn't on the map.")] Along? along = null,
        [Description("From get_garden_map, when it stands by itself and there's more than one.")] string? areaId = null, [Description(Ends)] int x1Cm = 0, int y1Cm = 0, int x2Cm = 0, int y2Cm = 0, [Description("Nothing gets through it. A wall always does.")] bool blocksSun = false,
        [Description("What's growing that it's for, from list_plantings: it climbs this from now on.")] string? plantingId = null, string? name = null, string? note = null, CancellationToken ct = default) =>
        Of(await api.AddSupportAsync(new() { Kind = (SupportKind)kind, HeightCm = heightCm, BedId = bedId ?? "", Along = (Edge)(along ?? 0), AreaId = areaId ?? "", X1Cm = x1Cm, Y1Cm = y1Cm, X2Cm = x2Cm, Y2Cm = y2Cm, BlocksSun = blocksSun, Name = name ?? "", Note = note ?? "" }, plantingId ?? "", ct));

    [Rpc("ListSupports", "UpdateSupport")]
    [McpServerTool(Name = "change_support", Title = "Change something to climb", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes a trellis or the like. Only what's given changes. With an empty bedId it stands by itself, and needs its ends.")]
    public async Task<string> Change([Description("From list_supports.")] string supportId, MadeAs? kind = null, [Description("10 to 600.")] int? heightCm = null, [Description("From list_beds.")] string? bedId = null, Along? along = null,
        [Description("From get_garden_map.")] string? areaId = null, [Description(Ends)] int? x1Cm = null, int? y1Cm = null, int? x2Cm = null, int? y2Cm = null, bool? blocksSun = null, string? name = null, string? note = null, CancellationToken ct = default)
    {
        var support = GardenTools.Find(await api.SupportsAsync(ct), s => s.Id, supportId, "list_supports").Clone();
        // On another bed it's along what's said, and nothing is kept of the last one.
        support.Along = along is { } edge ? (Edge)edge : Edge.Unspecified;
        (support.Kind, support.HeightCm, support.BedId, support.AreaId) = (kind is { } k ? (SupportKind)k : support.Kind, heightCm ?? support.HeightCm, bedId ?? support.BedId, areaId ?? support.AreaId);
        (support.X1Cm, support.Y1Cm, support.X2Cm, support.Y2Cm) = (x1Cm ?? support.X1Cm, y1Cm ?? support.Y1Cm, x2Cm ?? support.X2Cm, y2Cm ?? support.Y2Cm);
        (support.BlocksSun, support.Name, support.Note) = (blocksSun ?? support.BlocksSun, name ?? support.Name, note ?? support.Note);
        return Of(await api.SaveSupportAsync(support, ct));
    }

    [Rpc("DeleteSupport"), AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_support", Title = "Remove something to climb", Destructive = true, OpenWorld = false), Description("Removes a trellis or the like. What was climbing it stays, with nothing to climb.")]
    public async Task<string> Remove([Description("From list_supports.")] string supportId, CancellationToken ct)
    {
        await api.RemoveSupportAsync(supportId, ct);
        return "Removed.";
    }

    [Rpc("ListSupports")]
    private async Task<string?> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove {AsksFirstAttribute.Named(GardenTools.Held(call, "supportId", await api.SupportsAsync(ct), s => s.Id).Called)} from the garden.";
}
