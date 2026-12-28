using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Protobuf;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<SeedsLeft>))]
public enum SeedsLeft { Plenty = 1, Some, NearlyOut, None }

[JsonConverter(typeof(JsonStringEnumConverter<SeedsFrom>))]
public enum SeedsFrom { Bought = 1, SavedFromOurOwn, Given }

public sealed record PacketToAdd(
    [property: Description("As the kitchen would say it: \"Beans\". One that isn't in list_plants is added there.")] string Plant,
    string? Variety = null, SeedsLeft Left = SeedsLeft.Plenty, SeedsFrom From = SeedsFrom.Bought,
    [property: Description("When it was packed or saved, YYYY-MM-DD.")] string? PackedOn = null, [property: Description("As printed, YYYY-MM-DD.")] string? UseBy = null,
    [property: Description("Where it's kept: \"Shed tin\".")] string? KeptIn = null, string? Supplier = null, string? Note = null);

/// <summary>The seed box for assistants.</summary>
[McpServerToolType]
internal sealed class SeedTools(PotagerClient api)
{
    internal const string FromSeeds = "From list_seeds.";

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("ListSeedPackets")]
    [McpServerTool(Name = "list_seeds", Title = "The seed box", ReadOnly = true, OpenWorld = false), Description("The packets of seed the family has: how much is left, whether each is still good (no age: it can't be said), and whether it can be sown now.")]
    public async Task<string> Seeds([Description("True for those with none left too.")] bool usedUp = false, CancellationToken ct = default) => Of(new ListSeedPacketsResponse { Packets = { await api.SeedsAsync(usedUp, ct) } });

    [Rpc("GetSeedPacket")]
    [McpServerTool(Name = "seed_packet", Title = "A packet's record", ReadOnly = true, OpenWorld = false), Description("One packet, and how each sowing from it came up and went.")]
    public async Task<string> Packet([Description(FromSeeds)] string packetId, CancellationToken ct) => Of(await api.SeedAsync(packetId, ct));

    [Rpc("AddSeedPackets")]
    [McpServerTool(Name = "add_seeds", Title = "Add seed packets", Destructive = false, OpenWorld = false), Description("Adds up to 40 packets at once, all or none. Only say what the packet or the person says.")]
    public async Task<string> Add(PacketToAdd[] packets, CancellationToken ct) => Of(new AddSeedPacketsResponse
    {
        Packets =
        {
            await api.AddSeedsAsync(packets.Select(p => new SeedPacket
            {
                PlantName = p.Plant, Variety = p.Variety ?? "", Left = (SeedLeft)p.Left, Origin = (SeedOrigin)p.From, PackedOn = p.PackedOn ?? "", UseBy = p.UseBy ?? "", KeptIn = p.KeptIn ?? "", Supplier = p.Supplier ?? "", Note = p.Note ?? "",
            }), ct),
        },
    });

    [Rpc("GetSeedPacket", "UpdateSeedPacket")]
    [McpServerTool(Name = "update_seed_packet", Title = "Change a seed packet", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes a packet, or says how much is left. Only what's given changes; 0 or empty means not known. Its days are used instead of the plant's for what's sown from it.")]
    public async Task<string> Update([Description(FromSeeds)] string packetId, SeedsLeft? left = null, [Description("For seed big enough to count.")] int? seedsLeft = null, string? variety = null, SeedsFrom? from = null, string? supplier = null,
        [Description("YYYY-MM-DD.")] string? packedOn = null, [Description("YYYY-MM-DD.")] string? useBy = null, string? keptIn = null, int? depthMm = null, int? spacingCm = null, int? rowSpacingCm = null, int? daysFrom = null, int? daysTo = null, string? note = null, CancellationToken ct = default)
    {
        var p = (await api.SeedAsync(packetId, ct)).Packet;
        (p.Left, p.SeedsLeft, p.Variety, p.Origin) = (left is { } l ? (SeedLeft)l : p.Left, seedsLeft ?? p.SeedsLeft, variety ?? p.Variety, from is { } f ? (SeedOrigin)f : p.Origin);
        (p.Supplier, p.PackedOn, p.UseBy, p.KeptIn, p.Note) = (supplier ?? p.Supplier, packedOn ?? p.PackedOn, useBy ?? p.UseBy, keptIn ?? p.KeptIn, note ?? p.Note);
        (p.DepthMm, p.SpacingCm, p.RowSpacingCm, p.DaysFrom, p.DaysTo) = (depthMm ?? p.DepthMm, spacingCm ?? p.SpacingCm, rowSpacingCm ?? p.RowSpacingCm, daysFrom ?? p.DaysFrom, daysTo ?? p.DaysTo);
        return Of(await api.SaveSeedAsync(p, ct));
    }

    [Rpc("DeleteSeedPacket"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_seed_packet", Title = "Remove a seed packet", Destructive = true, OpenWorld = false), Description("Removes a packet added by mistake. For one that's empty use update_seed_packet with left None.")]
    public async Task<string> Delete([Description(FromSeeds)] string packetId, CancellationToken ct)
    {
        await api.RemoveSeedAsync(packetId, ct);
        return "Removed.";
    }

    [Rpc("ListSeedPackets")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var packet = GardenTools.Held(call, "packetId", await api.SeedsAsync(usedUp: true, ct), p => p.Id);
        return $"Remove the packet of {AsksFirstAttribute.Named(GardenText.Named(packet.PlantName, packet.Variety))} from the seed box.";
    }

    [Rpc("ListSeedsToBuy")]
    [McpServerTool(Name = "seeds_to_buy", Title = "Seeds to buy", ReadOnly = true, OpenWorld = false), Description("What's on the family's list, can go in now or within six weeks, and has no good seed in the box.")]
    public async Task<string> ToBuy(CancellationToken ct) => Of(new ListSeedsToBuyResponse { Seeds = { await api.SeedsToBuyAsync(ct) } });
}
