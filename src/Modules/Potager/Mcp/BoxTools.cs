using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<WasLeft>))]
public enum WasLeft { Empty = 1, AboutHalf, NearlyFull, ThreeQuarters, Quarter, Full }

/// <summary>Wicking boxes for assistants.</summary>
[McpServerToolType]
internal sealed class BoxTools(PotagerClient api)
{
    private const string FromBoxes = "From list_boxes.";

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("ListBoxes")]
    [McpServerTool(Name = "list_boxes", Title = "Wicking boxes", ReadOnly = true, OpenWorld = false), Description("Each box that holds water underneath: about how much is left and the day to fill it by, the soonest first. They're estimates: say so.")]
    public async Task<string> Boxes(CancellationToken ct) => Of(new ListBoxesResponse { Boxes = { await api.BoxesAsync(ct) } });

    [Rpc("RecordFill")]
    [McpServerTool(Name = "fill_box", Title = "Say a box was filled", Destructive = false, OpenWorld = false), Description("Records that a wicking box was filled to the top, or with onlyLooked just what its float shows. What was left in it before teaches the estimate: only when they say.")]
    public async Task<string> Fill([Description(FromBoxes)] string bedId, WasLeft? wasLeft = null, [Description("Nothing was added: wasLeft is what the float shows. Only for a box that has one.")] bool onlyLooked = false, [Description("RFC 3339 with its offset. Leave out for now.")] string? filledAt = null, CancellationToken ct = default) =>
        Of(await api.FillAsync(new RecordFillRequest { BedId = bedId, Found = (Found)(wasLeft ?? 0), OnlyLooked = onlyLooked, FilledAt = filledAt ?? "" }, ct));

    [Rpc("ListFills")]
    [McpServerTool(Name = "list_fills", Title = "When a box was filled", ReadOnly = true, OpenWorld = false), Description("The times a wicking box was filled, the latest first.")]
    public async Task<string> Fills([Description(FromBoxes)] string bedId, CancellationToken ct) => Of(new ListFillsResponse { Fills = { await api.FillsAsync(bedId, ct) } });

    [Rpc("DeleteFill"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_fill", Title = "Remove a fill", Destructive = true, OpenWorld = false), Description("Removes a fill recorded by mistake.")]
    public async Task<string> Delete([Description(FromBoxes)] string bedId, [Description("From list_fills.")] string fillId, CancellationToken ct)
    {
        await api.RemoveFillAsync(fillId, ct);
        return "Removed.";
    }

    [Rpc("ListBoxes", "ListFills")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var box = GardenTools.Held(call, "bedId", await api.BoxesAsync(ct), b => b.BedId);
        var fill = GardenTools.Held(call, "fillId", await api.FillsAsync(box.BedId, ct), f => f.Id);
        return $"Remove the filling of {AsksFirstAttribute.Named(box.BedName)} at {DateTimeOffset.Parse(fill.FilledAt, CultureInfo.InvariantCulture):yyyy-MM-dd HH:mm} UTC{(fill.FilledBy.Length > 0 ? $" by {AsksFirstAttribute.Named(fill.FilledBy)}" : "")}.";
    }
}
