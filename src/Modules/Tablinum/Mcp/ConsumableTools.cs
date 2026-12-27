using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Web;

namespace Tablinum.Mcp;

/// <summary>What jobs use up, and the trades who are called in.</summary>
[McpServerToolType]
internal sealed class ConsumableTools(TablinumClient api)
{
    private const string FromList = "From list_consumables.";

    [Rpc("ListConsumables")]
    [McpServerTool(Name = "list_consumables", Title = "Consumables", ReadOnly = true, OpenWorld = false)]
    [Description("Filters, batteries and the like: exact size or part number, how many are left, the jobs that use each, and how many to buy (shortBy) by when.")]
    public async Task<string> List(CancellationToken ct) => HouseGuide.Json("consumables", await api.ConsumablesAsync(ct));

    [Rpc("CreateConsumable")]
    [McpServerTool(Name = "add_consumable", Title = "Add a consumable", Destructive = false, OpenWorld = false)]
    [Description("Adds something jobs use up. Say which jobs use it with update_upkeep_job.")]
    public async Task<string> Add(string name, [Description("The exact size or part number.")] string? size = null, int left = 0, [Description("Where it's bought, say.")] string? note = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(new Consumable { Name = name, Size = size ?? "", Left = left, Note = note ?? "" }, ct));

    [Rpc("ListConsumables", "UpdateConsumable")]
    [McpServerTool(Name = "update_consumable", Title = "Change a consumable", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a consumable's name, size or note. Only what's given changes. For how many there are, use count_consumable.")]
    public async Task<string> Update([Description(FromList)] string consumableId, string? name = null, string? size = null, string? note = null, CancellationToken ct = default)
    {
        var one = HouseGuide.Find("consumableId", consumableId, await api.ConsumablesAsync(ct), c => c.Id);
        (one.Name, one.Size, one.Note) = (name ?? one.Name, size ?? one.Size, note ?? one.Note);
        return HouseGuide.Json(await api.SaveAsync(one, ct));
    }

    [Rpc("CountConsumable")]
    [McpServerTool(Name = "count_consumable", Title = "How many are left", Destructive = false, OpenWorld = false)]
    [Description("Says how many of a consumable were bought, which is added to what's there, or how many are left now.")]
    public async Task<string> Count([Description(FromList)] string consumableId, int? bought = null, int? left = null, [Description("With bought: a new UUID for this purchase. Send the same one when trying again, and it's added once.")] string? purchaseId = null, CancellationToken ct = default)
    {
        var count = new CountConsumableRequest { Id = consumableId };
        if (bought is { } more) (count.Bought, count.PurchaseId) = (more, purchaseId ?? ""); else if (left is { } now) count.Left = now;
        return HouseGuide.Json(await api.CountAsync(count, ct));
    }

    [Rpc("DeleteConsumable"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_consumable", Title = "Delete a consumable", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a consumable, from the jobs that use it too.")]
    public async Task<string> Delete([Description(FromList)] string consumableId, CancellationToken ct)
    {
        await api.DeleteConsumableAsync(consumableId, ct);
        return "Deleted.";
    }

    [Rpc("ListConsumables")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete the consumable {AsksFirstAttribute.Named(HouseGuide.Held(call, "consumableId", await api.ConsumablesAsync(ct), c => c.Id).Name)}, from the jobs that use it too.";

    [Rpc("ListTrades")]
    [McpServerTool(Name = "list_trades", Title = "Trades", ReadOnly = true, OpenWorld = false)]
    [Description("The trades the household calls: what they do, their number, and the last thing they did and what it cost.")]
    public async Task<string> Trades(CancellationToken ct) => HouseGuide.Json("trades", await api.TradesAsync(ct));

    [Rpc("CreateTrade")]
    [McpServerTool(Name = "add_trade", Title = "Add a trade", Destructive = false, OpenWorld = false)]
    [Description("Adds somebody the household calls in.")]
    public async Task<string> AddTrade(string name, [Description("\"Plumber\".")] string? does = null, string? phone = null, string? note = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.SaveAsync(new Trade { Name = name, Does = does ?? "", Phone = phone ?? "", Note = note ?? "" }, ct));

    [Rpc("ListTrades", "UpdateTrade")]
    [McpServerTool(Name = "update_trade", Title = "Change a trade", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a trade. Only what's given changes.")]
    public async Task<string> UpdateTrade([Description("From list_trades.")] string tradeId, string? name = null, string? does = null, string? phone = null, string? note = null, CancellationToken ct = default)
    {
        var one = HouseGuide.Find("tradeId", tradeId, await api.TradesAsync(ct), t => t.Id);
        (one.Name, one.Does, one.Phone, one.Note) = (name ?? one.Name, does ?? one.Does, phone ?? one.Phone, note ?? one.Note);
        return HouseGuide.Json(await api.SaveAsync(one, ct));
    }

    [Rpc("DeleteTrade"), AsksFirst(Says = nameof(SaysDeleteTrade))]
    [McpServerTool(Name = "delete_trade", Title = "Delete a trade", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a trade. What they did keeps their name.")]
    public async Task<string> DeleteTrade([Description("From list_trades.")] string tradeId, CancellationToken ct)
    {
        await api.DeleteTradeAsync(tradeId, ct);
        return "Deleted.";
    }

    [Rpc("ListTrades")]
    private async Task<string?> SaysDeleteTrade(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete the trade {AsksFirstAttribute.Named(HouseGuide.Held(call, "tradeId", await api.TradesAsync(ct), t => t.Id).Name)}.";
}
