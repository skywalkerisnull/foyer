using System.ComponentModel;
using System.Text.Json;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>When the weather looks suitable for spraying, for assistants. Never what to spray, nor how much.</summary>
[McpServerToolType]
internal sealed class SprayTools(PotagerClient api)
{
    private const string FromLabel = "Only what the family reads from their own label. Never fill in anything yourself, and there is nowhere for an amount, a rate or a mix.", FromProducts = "From list_spray_products.";
    private const string Hours = "Hours without rain the label asks for afterwards, 1 to 72. 0 when it doesn't say.", Most = "The label's \"not above\", in °C, 10 to 45. 0 when it doesn't say.", Bees = "The label warns about bees.";

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("GetSprayOutlook")]
    [McpServerTool(Name = "spray_outlook", Title = "When to spray", ReadOnly = true, OpenWorld = false), Description("Whether the weather looks suitable for spraying now, why not, and the next times in three days. It judges the weather only: always pass on its label line, and its line on bees when there is one. When it can't say, say so.")]
    public async Task<string> Outlook([Description(FromProducts + " Leave out for anything.")] string? productId = null, CancellationToken ct = default) => Of(await api.SprayOutlookAsync(productId ?? "", ct));

    [Rpc("ListSprayProducts")]
    [McpServerTool(Name = "list_spray_products", Title = "What's sprayed", ReadOnly = true, OpenWorld = false), Description("What the family sprays, with what they've typed from its labels.")]
    public async Task<string> List(CancellationToken ct) => Of(new ListSprayProductsResponse { Products = { await api.SprayProductsAsync(ct) } });

    [Rpc("CreateSprayProduct")]
    [McpServerTool(Name = "add_spray_product", Title = "Add something you spray", Destructive = false, OpenWorld = false), Description("Adds something the family sprays. " + FromLabel)]
    public async Task<string> Add(string name, string? usedFor = null, [Description(Hours)] int rainFreeHours = 0, [Description(Most)] int maxC = 0, [Description(Bees)] bool beeWarning = false, string? note = null, CancellationToken ct = default) =>
        Of(await api.AddSprayProductAsync(new() { Name = name, UsedFor = usedFor ?? "", RainFreeHours = rainFreeHours, MaxC = maxC, BeeWarning = beeWarning, Note = note ?? "" }, ct));

    [Rpc("ListSprayProducts", "UpdateSprayProduct")]
    [McpServerTool(Name = "change_spray_product", Title = "Change something you spray", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes something the family sprays. Only what's given changes. " + FromLabel)]
    public async Task<string> Change([Description(FromProducts)] string productId, string? name = null, string? usedFor = null, [Description(Hours)] int? rainFreeHours = null, [Description(Most)] int? maxC = null, [Description(Bees)] bool? beeWarning = null, string? note = null, CancellationToken ct = default)
    {
        var product = GardenTools.Find(await api.SprayProductsAsync(ct), p => p.Id, productId, "list_spray_products").Clone();
        (product.Name, product.UsedFor, product.Note) = (name ?? product.Name, usedFor ?? product.UsedFor, note ?? product.Note);
        (product.RainFreeHours, product.MaxC, product.BeeWarning) = (rainFreeHours ?? product.RainFreeHours, maxC ?? product.MaxC, beeWarning ?? product.BeeWarning);
        return Of(await api.SaveSprayProductAsync(product, ct));
    }

    [Rpc("DeleteSprayProduct"), AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_spray_product", Title = "Remove something you spray", Destructive = true, OpenWorld = false), Description("Removes something from what the family sprays.")]
    public async Task<string> Remove([Description(FromProducts)] string productId, CancellationToken ct)
    {
        await api.RemoveSprayProductAsync(productId, ct);
        return "Removed.";
    }

    [Rpc("ListSprayProducts")]
    private async Task<string?> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove {AsksFirstAttribute.Named(GardenTools.Held(call, "productId", await api.SprayProductsAsync(ct), p => p.Id).Name)} from what you spray.";
}
