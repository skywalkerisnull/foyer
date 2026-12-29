using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Notifications;

/// <summary>Each caller's own devices and choices.</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class NotificationsGrpcService(HomeDbContext db, PersonDirectory people, ModuleSet modules, PartsStore parts, IFeatures features, VapidKeys vapid, Notifier notifier, Assistants.AssistantStore assistants, SettingsReader settings, HouseholdSettings house, IConfiguration configuration, TimeProvider clock)
    : NotificationService.NotificationServiceBase
{
    private static readonly NotificationKind Test = new("test", "Test", "", GoodFor: TimeSpan.FromMinutes(10));

    public override async Task<GetVapidPublicKeyResponse> GetVapidPublicKey(GetVapidPublicKeyRequest request, ServerCallContext context) =>
        new() { PublicKey = (await vapid.GetAsync(context.CancellationToken)).PublicKey };

    public override async Task<CreatePushDeviceResponse> CreatePushDevice(CreatePushDeviceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var given = request.Device ?? throw RpcErrors.Invalid("device", "Give the browser's subscription.");
        var (endpoint, p256dh, auth, name) = (given.Endpoint.Trim(), given.P256Dh.Trim(), given.Auth.Trim(), given.Label.Trim());
        var errors = PushEndpoints.Problems(endpoint, p256dh, auth);
        if (name.Length > PushEndpoints.MaxLabel) errors["label"] = $"Keep the name to {PushEndpoints.MaxLabel} characters.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        var (me, isAdult) = await MeAsync(context);
        var label = name.Length > 0 ? name : PushEndpoints.LabelFor(context.GetHttpContext().Request.Headers.UserAgent, endpoint);
        if (label.Length > PushEndpoints.MaxLabel) label = label[..PushEndpoints.MaxLabel];
        for (var attempt = 1; ; attempt++)
        {
            // The same browser subscribing again is the same device: kept up to date, and the caller's now.
            var device = await db.PushDevices.FirstOrDefaultAsync(d => d.Endpoint == endpoint, ct);
            if (device?.PersonId != me && await db.PushDevices.CountAsync(d => d.PersonId == me, ct) >= settings.Get(ServerSettings.DevicesEach))
            {
                throw RpcErrors.FailedPrecondition($"That's {settings.Get(ServerSettings.DevicesEach)} devices already: remove one first.");
            }

            if (device is null)
            {
                device = new PushDeviceEntity { Id = Guid.CreateVersion7(), Endpoint = endpoint, P256dh = "", Auth = "", CreatedAt = clock.GetUtcNow() };
                db.PushDevices.Add(device);
            }

            // Signed up again with no name given, it keeps the one it had.
            if (name.Length > 0 || device.Label.Length == 0 || device.PersonId != me) device.Label = label;
            (device.PersonId, device.IsAdult, device.P256dh, device.Auth, device.Enabled, device.Failures) = (me, isAdult, p256dh, auth, true, 0);
            try
            {
                await db.SaveChangesAsync(ct);
                return new CreatePushDeviceResponse { Device = ToContract(device) };
            }
            catch (DbUpdateException e) when (attempt < 3 && e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear(); // posted twice at once: the other got in first, so update that one
            }
        }
    }

    public override async Task<ListPushDevicesResponse> ListPushDevices(ListPushDevicesRequest request, ServerCallContext context)
    {
        var (me, _) = await MeAsync(context);
        var devices = await db.PushDevices.AsNoTracking().Where(d => d.PersonId == me).OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync(context.CancellationToken);
        return new ListPushDevicesResponse { Devices = { devices.Select(ToContract) } };
    }

    public override async Task<UpdatePushDeviceResponse> UpdatePushDevice(UpdatePushDeviceRequest request, ServerCallContext context)
    {
        if (request.HasLabel && request.Label.Trim().Length > PushEndpoints.MaxLabel) throw RpcErrors.Invalid("label", $"Keep the name to {PushEndpoints.MaxLabel} characters.");
        var device = await MineAsync(request.Id, context);
        if (request.HasEnabled) device.Enabled = request.Enabled;
        if (request.HasLabel) device.Label = request.Label.Trim();
        await db.SaveChangesAsync(context.CancellationToken);
        return new UpdatePushDeviceResponse { Device = ToContract(device) };
    }

    public override async Task<DeletePushDeviceResponse> DeletePushDevice(DeletePushDeviceRequest request, ServerCallContext context)
    {
        db.PushDevices.Remove(await MineAsync(request.Id, context));
        await db.SaveChangesAsync(context.CancellationToken);
        return new DeletePushDeviceResponse();
    }

    public override async Task<GetNotificationPreferencesResponse> GetNotificationPreferences(GetNotificationPreferencesRequest request, ServerCallContext context) =>
        new() { Preferences = PreferencesOf((await MeAsync(context)).Id, await KindsAsync(context)) };

    public override async Task<UpdateNotificationPreferencesResponse> UpdateNotificationPreferences(UpdateNotificationPreferencesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var kinds = await KindsAsync(context);
        var errors = new Dictionary<string, string>();
        var changes = new List<(string Key, bool Enabled, NotificationLead? Lead)>();
        foreach (var setting in request.Kinds.GroupBy(k => k.Kind).Select(g => g.Last()))
        {
            NotificationLead? lead = null;
            if (kinds.FirstOrDefault(k => k.Key == setting.Kind) is not { Kind: { } kind })
            {
                errors["kinds"] = "There's no such kind of notification.";
                continue;
            }

            if (setting.Lead is { } given)
            {
                if (kind.Lead is null) errors["lead"] = $"\"{kind.Title}\" has no time ahead to set.";
                else if (given.DaysBefore is < 0 or > NotificationLead.MaxDays) errors["lead.days_before"] = $"Say how many days before: 0 to {NotificationLead.MaxDays}.";
                else if (!TimeOnly.TryParseExact(given.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) errors["lead.time"] = "Give the time as HH:mm, like 17:00.";
                else lead = new NotificationLead(given.DaysBefore, time);
            }

            changes.Add((setting.Kind, setting.Enabled, lead));
        }

        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        var (me, _) = await MeAsync(context);
        var said = changes.SelectMany(c => c.Lead is not { } lead ? [SettingChange.Value(c.Key + NotificationSettings.On, From.Person, c.Enabled ? "true" : "false", me)] : new[]
        {
            SettingChange.Value(c.Key + NotificationSettings.On, From.Person, c.Enabled ? "true" : "false", me),
            SettingChange.Value(c.Key + NotificationSettings.Days, From.Person, lead.DaysBefore.ToString(CultureInfo.InvariantCulture), me),
            SettingChange.Value(c.Key + NotificationSettings.Time, From.Person, lead.Time.ToString("HH:mm", CultureInfo.InvariantCulture), me),
        });
        try
        {
            await house.WriteAsync([.. said], await Asker.OfAsync(context.GetHttpContext().User, me, configuration, parts, ct), ct);
        }
        catch (SettingNotTheirsException no)
        {
            throw RpcErrors.PermissionDenied(no.Message);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("kinds", no.Message);
        }

        return new UpdateNotificationPreferencesResponse { Preferences = PreferencesOf(me, kinds) };
    }

    public override async Task<SendTestNotificationResponse> SendTestNotification(SendTestNotificationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (me, _) = await MeAsync(context);
        if (!await db.PushDevices.AnyAsync(d => d.PersonId == me && d.Enabled, ct)) throw RpcErrors.FailedPrecondition("Turn on notifications on a phone first: there's nowhere to send it.");
        var (delivered, failed) = await notifier.SendAsync(me, "home", Test, new Notice("Foyer notifications are on", "This is what they look like. Tap to see your settings.", "/notifications", "test"), null, false, ct);
        return new SendTestNotificationResponse { Delivered = delivered, Failed = failed };
    }

    /// <summary>The kinds of the parts that are on and theirs to open, whether or not they're running just now.</summary>
    private async Task<IReadOnlyList<(string Part, string Key, NotificationKind Kind)>> KindsAsync(ServerCallContext context)
    {
        var kinds = new List<(string, string, NotificationKind)>();
        foreach (var part in modules.Known.Where(m => m.Notifications is not null))
        {
            if (await parts.StateAsync(part.Id, context.GetHttpContext().User, ct: context.CancellationToken) == PartState.Hidden) continue;
            kinds.AddRange(part.Notifications!.Where(k => k.Feature is null || features.On(k.Feature)).Select(k => (part.Id, Notifier.Key(part.Id, k), k)));
        }

        // Foyer's own, where there are assistants to ask anything.
        if (assistants.Names.Count > 0) kinds.Add((Assistants.AssistantProof.Home, Notifier.Key(Assistants.AssistantProof.Home, Assistants.AssistantStore.Asking), Assistants.AssistantStore.Asking));
        return kinds;
    }

    private NotificationPreferences PreferencesOf(Guid me, IReadOnlyList<(string Part, string Key, NotificationKind Kind)> kinds)
    {
        var preferences = new NotificationPreferences();
        foreach (var (part, key, kind) in kinds)
        {
            var setting = new NotificationKindSetting { Kind = key, Title = kind.Title, Description = kind.Description, Enabled = settings.Get(NotificationSettings.IsOn(key, kind), me), DefaultEnabled = kind.DefaultOn, Part = part };
            if (notifier.LeadOf(key, kind, me) is { } lead) setting.Lead = new() { DaysBefore = lead.DaysBefore, Time = lead.Time.ToString("HH:mm", CultureInfo.InvariantCulture) };
            preferences.Kinds.Add(setting);
        }

        return preferences;
    }

    private async Task<(Guid Id, bool IsAdult)> MeAsync(ServerCallContext context)
    {
        var signIn = PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household.");
        return ((await people.EnsureAsync(signIn, context.CancellationToken)).Id, signIn.IsAdult);
    }

    /// <summary>One of the caller's own. Another person's is NOT_FOUND, as if it weren't there.</summary>
    private async Task<PushDeviceEntity> MineAsync(string id, ServerCallContext context)
    {
        var (me, _) = await MeAsync(context);
        return Guid.TryParse(id, out var key) && await db.PushDevices.FirstOrDefaultAsync(d => d.Id == key && d.PersonId == me, context.CancellationToken) is { } device ? device : throw RpcErrors.NotFound("Device");
    }

    private static PushDevice ToContract(PushDeviceEntity d)
    {
        var device = new PushDevice { Id = d.Id.ToString(), Endpoint = d.Endpoint, Label = d.Label, Enabled = d.Enabled, CreateTime = Timestamp.FromDateTimeOffset(d.CreatedAt), PushService = PushEndpoints.Service(d.Endpoint) };
        if (d.LastSentAt is { } sent) device.LastSentTime = Timestamp.FromDateTimeOffset(sent);
        return device;
    }
}
