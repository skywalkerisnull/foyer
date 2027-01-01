using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

/// <summary>When the weather looks suitable for spraying, for assistants, and what was sprayed. Never what to spray, nor how much.</summary>
[McpServerToolType]
internal sealed class SprayTools(PotagerClient api)
{
    private const string FromLabel = "Only what the family reads from their own label. Never fill in anything yourself, and there is nowhere for an amount, a rate or a mix.", FromProducts = "From list_spray_products.";
    private const string Hours = "Hours without rain the label asks for afterwards, 1 to 72. 0 when it doesn't say.", Most = "The label's \"not above\", in °C, 10 to 45. 0 when it doesn't say.", Bees = "The label warns about bees.";
    private const string Picking = "The label's days before picking, its withholding period, 0 to 365. 0 only when the label says there are none. Leave out when it doesn't say or they don't know: never assume 0.", KeepOff = "Hours the label says to keep children and pets off, 1 to 336. 0 when it doesn't say.", KeepDry = "The label says to keep them off until it's dry.", Again = "The label's days before spraying again, 1 to 365. 0 when it doesn't say.";

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("GetSprayOutlook")]
    [McpServerTool(Name = "spray_outlook", Title = "When to spray", ReadOnly = true, OpenWorld = false), Description("Whether the weather looks suitable for spraying now, why not, and the next times in three days. It judges the weather only: always pass on its label line, and its line on bees when there is one. When it can't say, say so.")]
    public async Task<string> Outlook([Description(FromProducts + " Leave out for anything.")] string? productId = null, CancellationToken ct = default) => Of(await api.SprayOutlookAsync(productId ?? "", ct));

    [Rpc("ListSprayProducts")]
    [McpServerTool(Name = "list_spray_products", Title = "What's sprayed", ReadOnly = true, OpenWorld = false), Description("What the family sprays, with what they've typed from its labels.")]
    public async Task<string> List(CancellationToken ct) => Of(new ListSprayProductsResponse { Products = { await api.SprayProductsAsync(ct) } });

    [Rpc("CreateSprayProduct")]
    [McpServerTool(Name = "add_spray_product", Title = "Add something you spray", Destructive = false, OpenWorld = false), Description("Adds something the family sprays. " + FromLabel)]
    public async Task<string> Add(string name, string? usedFor = null, [Description(Hours)] int rainFreeHours = 0, [Description(Most)] int maxC = 0, [Description(Bees)] bool beeWarning = false, string? note = null, [Description(Picking)] int? daysBeforePicking = null, [Description(Again)] int daysBeforeSprayingAgain = 0, [Description(KeepOff)] int keepOffHours = 0, [Description(KeepDry)] bool keepOffUntilDry = false, CancellationToken ct = default)
    {
        var product = new SprayProduct { Name = name, UsedFor = usedFor ?? "", RainFreeHours = rainFreeHours, MaxC = maxC, BeeWarning = beeWarning, Note = note ?? "", ReapplyDays = daysBeforeSprayingAgain, KeepOffHours = keepOffHours, KeepOffUntilDry = keepOffUntilDry };
        if (daysBeforePicking is { } days) product.WithholdingDays = days;
        return Of(await api.AddSprayProductAsync(product, ct));
    }

    [Rpc("ListSprayProducts", "UpdateSprayProduct")]
    [McpServerTool(Name = "change_spray_product", Title = "Change something you spray", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes something the family sprays. Only what's given changes. " + FromLabel)]
    public async Task<string> Change([Description(FromProducts)] string productId, string? name = null, string? usedFor = null, [Description(Hours)] int? rainFreeHours = null, [Description(Most)] int? maxC = null, [Description(Bees)] bool? beeWarning = null, string? note = null, [Description(Picking)] int? daysBeforePicking = null, [Description(Again)] int? daysBeforeSprayingAgain = null, [Description(KeepOff)] int? keepOffHours = null, [Description(KeepDry)] bool? keepOffUntilDry = null, CancellationToken ct = default)
    {
        var product = GardenTools.Find(await api.SprayProductsAsync(ct), p => p.Id, productId, "list_spray_products").Clone();
        (product.Name, product.UsedFor, product.Note) = (name ?? product.Name, usedFor ?? product.UsedFor, note ?? product.Note);
        (product.RainFreeHours, product.MaxC, product.BeeWarning) = (rainFreeHours ?? product.RainFreeHours, maxC ?? product.MaxC, beeWarning ?? product.BeeWarning);
        product.ReapplyDays = daysBeforeSprayingAgain ?? product.ReapplyDays;
        (product.KeepOffHours, product.KeepOffUntilDry) = (keepOffHours ?? product.KeepOffHours, keepOffUntilDry ?? product.KeepOffUntilDry);
        if (daysBeforePicking is { } days) product.WithholdingDays = days;
        return Of(await api.SaveSprayProductAsync(product, ct));
    }

    [Rpc("DeleteSprayProduct"), AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_spray_product", Title = "Remove something you spray", Destructive = true, OpenWorld = false), Description("Removes something from what the family sprays. What was sprayed stays in the diary.")]
    public async Task<string> Remove([Description(FromProducts)] string productId, CancellationToken ct)
    {
        await api.RemoveSprayProductAsync(productId, ct);
        return "Removed.";
    }

    [Rpc("ListSprayProducts")]
    private async Task<string?> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove {AsksFirstAttribute.Named(GardenTools.Held(call, "productId", await api.SprayProductsAsync(ct), p => p.Id).Name)} from what you spray.";

    [Rpc("ListSprays")]
    [McpServerTool(Name = "list_sprays", Title = "What was sprayed", ReadOnly = true, OpenWorld = false), Description("The spray diary, and noPicking: what may not be picked yet by its label, or whose label has to be checked first. Pass on what it says as it is. Nothing here says that anything is safe to eat.")]
    public async Task<string> Sprays([Description("From list_beds. Leave out for everywhere.")] string? bedId = null, [Description(GroundTools.FromGrounds)] string? groundId = null, CancellationToken ct = default) => Of(await api.SpraysAsync(bedId ?? "", ct, groundId ?? ""));

    [Rpc("RecordSpray")]
    [McpServerTool(Name = "record_spray", Title = "Record a spray", Destructive = false, OpenWorld = false), Description("Records something the family says they've sprayed. Give the beds that were sprayed all over, or only the plantings that were, or the lawns and hedges. When the product has no days before picking, and a bed or planting was sprayed, ask what its label says: give the days, or say the label doesn't. Never guess either. Pass on noPicking, keepOff and pantryNote.")]
    public async Task<string> Record([Description(FromProducts)] string productId, [Description("From list_beds: sprayed all over.")] string[]? bedIds = null, [Description("From list_plantings: only these.")] string[]? plantingIds = null, [Description("From list_lawns_and_hedges.")] string[]? groundIds = null, [Description("ISO 8601 with its offset. Leave out for now.")] string? sprayedAt = null,
        [Description("Only for a product that has none, from its label. 0 only when the label says there are none.")] int? daysBeforePicking = null, [Description("They've looked, and the label gives no days before picking.")] bool labelDoesntSay = false, string? note = null, [Description("The spraying chore this finishes, from list_garden_chores.")] string? choreId = null, CancellationToken ct = default)
    {
        var spray = new Spray { ProductId = productId, BedIds = { bedIds ?? [] }, PlantingIds = { plantingIds ?? [] }, GroundIds = { groundIds ?? [] }, SprayedAt = sprayedAt ?? "", Note = note ?? "" };
        if (daysBeforePicking is { } days) spray.WithholdingDays = days;
        return Of(await api.RecordSprayAsync(spray, labelDoesntSay, ct, chore: choreId ?? ""));
    }

    [Rpc("CorrectSprayDays")]
    [McpServerTool(Name = "correct_spray_days", Title = "Say whether earlier days were wrong", Destructive = true, Idempotent = true, OpenWorld = false), Description("After a product's days before picking are changed, sprays from before have askedDays, or askedToCheck when it has none now, in list_sprays: ask the person whether the old days were wrong for those too, and pass on what they say. Until then the longer is gone by. Never answer it for them.")]
    public async Task<string> Correct([Description(FromProducts)] string productId, [Description("From list_sprays: those with askedDays or askedToCheck.")] string[] sprayIds, [Description("Yes: those take these days too, or none. No: they keep their own.")] bool wereWrong, [Description("The askedDays they were asked about. Leave out for askedToCheck.")] int? days = null, CancellationToken ct = default)
    {
        var request = new CorrectSprayDaysRequest { ProductId = productId, SprayIds = { sprayIds }, WereWrong = wereWrong };
        if (days is { } its) request.WithholdingDays = its;
        await api.CorrectSprayDaysAsync(request, ct);
        return "Done.";
    }

    [Rpc("DeleteSpray"), AsksFirst(Says = nameof(SaysRemoveSpray))]
    [McpServerTool(Name = "remove_spray", Title = "Remove a spray", Destructive = true, OpenWorld = false), Description("Removes a spray recorded by mistake, and with it what it says about picking.")]
    public async Task<string> RemoveSpray([Description("From list_sprays.")] string sprayId, CancellationToken ct)
    {
        await api.RemoveSprayAsync(sprayId, ct);
        return "Removed.";
    }

    [Rpc("ListSprays")]
    private async Task<string?> SaysRemoveSpray(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var spray = GardenTools.Held(call, "sprayId", (await api.SpraysAsync(ct: ct)).Sprays, s => s.Id);
        return $"Remove the spraying of {AsksFirstAttribute.Named(spray.ProductName)} on {AsksFirstAttribute.Named(spray.Where)} at {DateTimeOffset.Parse(spray.SprayedAt, CultureInfo.InvariantCulture):yyyy-MM-dd HH:mm} UTC.{(spray.NoPicking.Length > 0 ? " Its warning about picking goes too." : "")}";
    }

    [Rpc("AskForSprayWindow")]
    [McpServerTool(Name = "tell_me_when_to_spray", Title = "Tell me when to spray", Destructive = false, Idempotent = true, OpenWorld = false), Description("Has Foyer tell this person, once, when the weather next looks suitable. It lasts two weeks, unless the home has it otherwise. Only when they ask for it.")]
    public async Task<string> Ask([Description(FromProducts + " Leave out for anything.")] string? productId = null, CancellationToken ct = default) => Of(await api.AskForSprayWindowAsync(productId ?? "", ct));

    [Rpc("StopAskingForSprayWindow")]
    [McpServerTool(Name = "stop_waiting_to_spray", Title = "Stop waiting to spray", Destructive = false, Idempotent = true, OpenWorld = false), Description("Stops waiting to be told when to spray.")]
    public async Task<string> Stop([Description("From spray_outlook, in waits.")] string waitId, CancellationToken ct)
    {
        await api.StopAskingForSprayWindowAsync(waitId, ct);
        return "Stopped.";
    }
}
