using System.ComponentModel;
using System.Text.Json;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>Lawns and hedges, for assistants.</summary>
[McpServerToolType]
internal sealed class GroundTools(PotagerClient api)
{
    internal const string FromGrounds = "From list_lawns_and_hedges.";
    private const string Ends = "On the map: centimetres from its area's top left corner. Two opposite corners of a lawn, or a hedge's two ends. Leave all four out for one that's only named.";

    public enum MadeAs { Lawn = 1, Hedge }

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("ListGrounds")]
    [McpServerTool(Name = "list_lawns_and_hedges", Title = "Lawns and hedges", ReadOnly = true, OpenWorld = false), Description("The lawns and hedges: where each is, how big, and whether its spray's label says to keep children and pets off now. Always pass that on.")]
    public async Task<string> List(CancellationToken ct) => Of(new ListGroundsResponse { Grounds = { await api.GroundsAsync(ct) } });

    [Rpc("CreateGround")]
    [McpServerTool(Name = "add_lawn_or_hedge", Title = "Add a lawn or hedge", Destructive = false, OpenWorld = false), Description("Adds a lawn or a hedge, on the map or only by name. Nothing is planted in one. Never guess a size.")]
    public async Task<string> Add(MadeAs kind, string name, [Description("From get_garden_map, when there's more than one.")] string? areaId = null, [Description(Ends)] int? x1Cm = null, int? y1Cm = null, int? x2Cm = null, int? y2Cm = null, [Description("A round or oval lawn.")] bool round = false,
        [Description("A lawn's size, if they know it.")] int squareMetres = 0, [Description("A hedge's length, if they know it.")] int lengthCm = 0, string? note = null, CancellationToken ct = default) =>
        Of(await api.AddGroundAsync(new()
        {
            Kind = (GroundKind)kind, Name = name, SquareMetres = squareMetres, LengthCm = lengthCm, Note = note ?? "",
            Place = (x1Cm ?? y1Cm ?? x2Cm ?? y2Cm) is null ? null : new() { AreaId = areaId ?? "", X1Cm = x1Cm ?? -1, Y1Cm = y1Cm ?? -1, X2Cm = x2Cm ?? -1, Y2Cm = y2Cm ?? -1, Round = round },
        }, ct));

    [Rpc("ListGrounds", "UpdateGround")]
    [McpServerTool(Name = "change_lawn_or_hedge", Title = "Change a lawn or hedge", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes a lawn or hedge. Only what's given changes.")]
    public async Task<string> Change([Description(FromGrounds)] string groundId, string? name = null, string? areaId = null, [Description(Ends)] int? x1Cm = null, int? y1Cm = null, int? x2Cm = null, int? y2Cm = null, bool? round = null, int? squareMetres = null, int? lengthCm = null, string? note = null,
        [Description("Takes it off the map, and keeps it by name.")] bool offTheMap = false, CancellationToken ct = default)
    {
        var ground = GardenTools.Find(await api.GroundsAsync(ct), g => g.Id, groundId, "list_lawns_and_hedges").Clone();
        (ground.Name, ground.SquareMetres, ground.LengthCm, ground.Note) = (name ?? ground.Name, squareMetres ?? ground.SquareMetres, lengthCm ?? ground.LengthCm, note ?? ground.Note);
        if (offTheMap) ground.Place = null;
        else if (areaId is not null || (x1Cm ?? y1Cm ?? x2Cm ?? y2Cm) is not null || (round is not null && ground.Place is not null))
        {
            ground.Place ??= new() { X1Cm = -1, Y1Cm = -1, X2Cm = -1, Y2Cm = -1 };
            var at = ground.Place;
            (at.AreaId, at.X1Cm, at.Y1Cm, at.X2Cm, at.Y2Cm, at.Round) = (areaId ?? at.AreaId, x1Cm ?? at.X1Cm, y1Cm ?? at.Y1Cm, x2Cm ?? at.X2Cm, y2Cm ?? at.Y2Cm, round ?? at.Round);
        }

        return Of(await api.SaveGroundAsync(ground, ct));
    }

    [Rpc("DeleteGround"), AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_lawn_or_hedge", Title = "Remove a lawn or hedge", Destructive = true, OpenWorld = false), Description("Removes a lawn or hedge with its chores and what was done to it. What was sprayed stays in the diary.")]
    public async Task<string> Remove([Description(FromGrounds)] string groundId, CancellationToken ct)
    {
        await api.RemoveGroundAsync(groundId, ct);
        return "Removed.";
    }

    [Rpc("ListGrounds")]
    private async Task<string?> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove {AsksFirstAttribute.Named(GardenTools.Held(call, "groundId", await api.GroundsAsync(ct), g => g.Id).Name)} from the garden, with its chores and what was done to it.";
}
