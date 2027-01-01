using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Web;

namespace Tablinum.Mcp;

/// <summary>Things that are in several rooms, and their batteries.</summary>
[McpServerToolType]
internal sealed class RoomTools(TablinumClient api)
{
    private const string FromList = "From list_rooms.";

    [Rpc("ListRooms")]
    [McpServerTool(Name = "list_rooms", Title = "Rooms of things", ReadOnly = true, OpenWorld = false)]
    [Description("The rooms of things that are in several, such as smoke alarms or sensors: each one's battery, when it was last changed, and the job when it's low. All of them, or one thing's.")]
    public async Task<string> List([Description("From list_things.")] string? thingId = null, CancellationToken ct = default) => HouseGuide.Json("rooms", await api.RoomsAsync(ct, thingId));

    [Rpc("AddRooms")]
    [McpServerTool(Name = "add_rooms", Title = "Add rooms to a thing", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Adds several rooms to a thing at once, each with the same battery. Ones it has already stay as they are. A job for the thing is then a round of its rooms.")]
    public async Task<string> Add([Description("From list_things.")] string thingId, string[] names, [Description("From list_consumables.")] string? batteryId = null, [Description("A battery that isn't one of the consumables yet: \"AA battery\".")] string? batteryName = null, [Description("How many each takes; 0 for none.")] int batteryCount = 0, CancellationToken ct = default) =>
        HouseGuide.Json("rooms", await api.AddRoomsAsync(new AddRoomsRequest { ThingId = thingId, Names = { names }, BatteryId = batteryId ?? "", BatteryName = batteryName ?? "", BatteryCount = batteryCount }, ct));

    [Rpc("ListRooms", "UpdateRoom")]
    [McpServerTool(Name = "update_room", Title = "Change a room", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes what's said of a thing's room. Only what's given changes; an empty text clears it.")]
    public async Task<string> Update([Description(FromList)] string roomId, string? name = null, string? note = null, [Description("From list_consumables.")] string? batteryId = null, int? batteryCount = null, [Description("When the battery was last changed, YYYY-MM-DD.")] string? batteryChanged = null, CancellationToken ct = default)
    {
        var room = HouseGuide.Find("roomId", roomId, await api.RoomsAsync(ct), r => r.Id);
        (room.Name, room.Note, room.BatteryId, room.BatteryCount, room.BatteryChanged) = (name ?? room.Name, note ?? room.Note, batteryId ?? room.BatteryId, batteryCount ?? room.BatteryCount, batteryChanged ?? room.BatteryChanged);
        if (room.BatteryId.Length == 0) room.BatteryName = "";
        return HouseGuide.Json(await api.SaveRoomAsync(room, ct));
    }

    [Rpc("DeleteRoom"), AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_room", Title = "Remove a room", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Removes a room from a thing, with the history of its batteries. It can't be undone.")]
    public async Task<string> Delete([Description(FromList)] string roomId, CancellationToken ct)
    {
        await api.DeleteRoomAsync(roomId, ct);
        return "Removed.";
    }

    [Rpc("ListRooms")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var room = HouseGuide.Held(call, "roomId", await api.RoomsAsync(ct), r => r.Id);
        return $"Remove the room {AsksFirstAttribute.Named(room.Name)} of {AsksFirstAttribute.Named(room.ThingName)}, with the history of its batteries.";
    }

    [Rpc("ReportLowBattery")]
    [McpServerTool(Name = "report_low_battery", Title = "A battery is low", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Makes a job for today to change a room's battery, and answers with it. Finishing it with finish_upkeep_job records the change. Only when the person says it's low.")]
    public async Task<string> Low([Description(FromList)] string roomId, [Description("Whose job it is, from list_household; leave out for anyone.")] string? personId = null, CancellationToken ct = default) =>
        HouseGuide.Json(await api.LowBatteryAsync(new ReportLowBatteryRequest { Id = roomId, PersonId = personId ?? "" }, ct));

    [Rpc("ListBatteryChanges")]
    [McpServerTool(Name = "list_battery_changes", Title = "How long batteries lasted", ReadOnly = true, OpenWorld = false)]
    [Description("When batteries were changed and how long the one before lasted, newest first: one thing's, or one room's. What happened; it says nothing of when the next will run low.")]
    public async Task<string> Changes([Description("From list_things.")] string? thingId = null, [Description(FromList)] string? roomId = null, CancellationToken ct = default) =>
        HouseGuide.Json("changes", await api.BatteryChangesAsync(ct, thingId, roomId));
}
