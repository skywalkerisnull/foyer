using System.ComponentModel;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>The caller's own notifications: what they're told about, the phones it goes to, and what they've cleared from "Needs a look".</summary>
[McpServerToolType]
internal sealed class NotificationTools(HomeClient api)
{
    private const string DeviceId = "From list_my_devices.";
    private const string Address = "The page's path and query within Foyer, e.g. /mise/plan.";
    private const string Keys = "The key of each, from needs_a_look.";

    [Rpc("GetNotificationPreferences")]
    [McpServerTool(Name = "get_notification_settings", Title = "My notifications", ReadOnly = true, OpenWorld = false)]
    [Description("What the caller gets notifications about: every kind from every part they can open, each on or off, and how long before for the kinds that come ahead of time. Only the caller's own.")]
    public async Task<string> Settings(CancellationToken ct) => Of(await api.KindsAsync(ct));

    [Rpc("UpdateNotificationPreferences", "GetNotificationPreferences")]
    [McpServerTool(Name = "set_notification", Title = "Change a notification", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Turns one kind of notification on or off for the caller, or sets how long before it comes. Only what's given changes.")]
    public async Task<string> Set(
        [Description("Its kind, from get_notification_settings, e.g. \"mise.start_by\".")] string kind,
        bool? enabled = null,
        [Description("How many days before, 0 to 7 (0: on the day). Only for a kind with a lead.")] int? daysBefore = null,
        [Description("At this time of day, HH:mm (household time), e.g. 17:00. Only for a kind with a lead.")] string? time = null,
        CancellationToken ct = default)
    {
        var now = (await api.KindsAsync(ct)).FirstOrDefault(k => k.Kind == kind) ?? throw new ModelContextProtocol.McpException("There's no such kind: check get_notification_settings.");
        var change = new NotificationKindSetting { Kind = kind, Enabled = enabled ?? now.Enabled };
        if (daysBefore is not null || time is not null) change.Lead = new() { DaysBefore = daysBefore ?? now.Lead?.DaysBefore ?? 0, Time = time ?? now.Lead?.Time ?? "" };
        await api.ChooseAsync([change], ct);
        return Of(await api.KindsAsync(ct));
    }

    [Rpc("ListPushDevices")]
    [McpServerTool(Name = "list_my_devices", Title = "My devices", ReadOnly = true, OpenWorld = false)]
    [Description("The phones and computers the caller gets notifications on, each on or off, with when one last reached it.")]
    public async Task<string> Devices(CancellationToken ct) => Json.Of(new ListPushDevicesResponse { Devices = { await api.DevicesAsync(ct) } });

    [Rpc("UpdatePushDevice")]
    [McpServerTool(Name = "set_device_notifications", Title = "Turn a device on or off", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Turns notifications on or off for one of the caller's devices, or renames it. Only what's given changes.")]
    public async Task<string> SetDevice([Description(DeviceId)] string deviceId, bool? enabled = null, [Description("A new name for it, e.g. \"Kitchen iPad\".")] string? name = null, CancellationToken ct = default) =>
        Json.Of(await api.ChangeDeviceAsync(deviceId, enabled, name, ct));

    [Rpc("DeletePushDevice")]
    [AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_device", Title = "Remove a device", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Removes one of the caller's devices: it gets no more notifications until it's turned on again from that phone. Ask first.")]
    public async Task<string> Remove([Description(DeviceId)] string deviceId, CancellationToken ct)
    {
        await api.RemoveDeviceAsync(deviceId, ct);
        return "Removed.";
    }

    [Rpc("SendTestNotification")]
    [McpServerTool(Name = "send_test_notification", Title = "Send a test", Destructive = false, OpenWorld = true)]
    [Description("Sends a test notification to each of the caller's devices that's on, and says how many it reached.")]
    public async Task<string> Test(CancellationToken ct) => Json.Of(await api.TestAsync(ct));

    [Rpc("ListPageRecipients")]
    [McpServerTool(Name = "who_can_be_sent_a_page", Title = "Who a page can be sent to", ReadOnly = true, OpenWorld = false)]
    [Description("The other adults at home one of Foyer's pages can be sent to, with the id of each: those who can open the part it's in.")]
    public async Task<string> PageRecipients([Description(Address)] string path, CancellationToken ct) => Json.Of(await api.PageRecipientsAsync(path, ct));

    [Rpc("SendPage", "ListPageRecipients")]
    [AsksFirst(Says = nameof(SaysSend))]
    [McpServerTool(Name = "send_page_to_phone", Title = "Send a page to a phone", Destructive = false, OpenWorld = true)]
    [Description("Sends a notification that opens one of Foyer's pages, to the caller's own devices or to another adult at home. Only when they ask for it. Sent to someone else, the caller is asked first. What it says can't be chosen.")]
    public async Task<string> SendPage([Description(Address)] string path, [Description("From list_my_devices. None for every one that's on. Only for the caller's own.")] string[]? deviceIds = null,
        [Description("From who_can_be_sent_a_page, for someone else. Left out, it's to the caller.")] string? personId = null, CancellationToken ct = default)
    {
        var sent = await api.SendPageAsync(path, deviceIds ?? [], personId, ct);
        return string.IsNullOrEmpty(personId) ? Json.Of(sent) : "Sent. It's under their bell, and on their phone if they have that on.";
    }

    [Rpc("ListPageRecipients")]
    private async Task<string?> SaysSend(IReadOnlyDictionary<string, System.Text.Json.JsonElement> call, CancellationToken ct)
    {
        // To their own phone needn't be asked.
        if (!call.TryGetValue("personId", out var who) || who.ToString() is not { Length: > 0 } id) return null;
        var path = call.TryGetValue("path", out var at) ? at.ToString() : "";
        var there = await api.PageRecipientsAsync(path, ct);
        return there.Recipients.FirstOrDefault(r => r.PersonId == id) is { } one ? $"Send {AsksFirstAttribute.Named(one.Name)} a notification that opens {AsksFirstAttribute.Named(path)}."
            : throw new ModelContextProtocol.McpException("Not found: check who_can_be_sent_a_page.");
    }

    [Rpc("GetVapidPublicKey", "CreatePushDevice")]
    [McpServerTool(Name = "push_signup_help", Title = "Notifications on a phone", ReadOnly = true, OpenWorld = false)]
    [Description("How a phone gets notifications. Signing one up is for its own browser, not an assistant: this says where.")]
    public string Help() => "Open Foyer on the phone, tap your initial at the top, then Notifications, then \"Turn on notifications on this phone\". On an iPhone, add Foyer to the Home Screen first (iOS 16.4 or later).";

    [Rpc("ListPushDevices")]
    private async Task<string> SaysRemove(IReadOnlyDictionary<string, System.Text.Json.JsonElement> call, CancellationToken ct) =>
        (await api.DevicesAsync(ct)).FirstOrDefault(d => call.TryGetValue("deviceId", out var id) && Guid.TryParse(id.ToString(), out var asked) && Guid.TryParse(d.Id, out var its) && asked == its) is { } device
            ? $"Stop notifications on {(device.Label.Length > 0 ? AsksFirstAttribute.Named(device.Label) : "a device with no name")} and remove it." : throw new ModelContextProtocol.McpException("Not found: check list_my_devices.");

    [Rpc("ClearAttention")]
    [McpServerTool(Name = "clear_needs_a_look", Title = "Clear what needs a look", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Takes things off the caller's own \"Needs a look\" and the number on their bell. It does none of them and marks nothing done, and each comes back when it's due again. Only when they ask for it to be cleared.")]
    public async Task<string> Clear([Description(Keys)] string[] keys, CancellationToken ct)
    {
        await api.ClearAttentionAsync(keys, ct: ct);
        return "Cleared from their list. Nothing was marked done.";
    }

    [Rpc("PutBackAttention")]
    [McpServerTool(Name = "put_back_needs_a_look", Title = "Put back what was cleared", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Puts what the caller cleared back on their \"Needs a look\".")]
    public async Task<string> PutBack([Description(Keys)] string[] keys, CancellationToken ct)
    {
        await api.PutBackAttentionAsync(keys, ct);
        return "Back on their list.";
    }

    private static string Of(IEnumerable<NotificationKindSetting> kinds) => Json.Of(new NotificationPreferences { Kinds = { kinds } });
}
