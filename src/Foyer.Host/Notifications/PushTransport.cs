using System.Net;
using System.Text.Json;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;

namespace Foyer.Host.Notifications;

/// <summary>What became of one push: taken by the push service, gone for good (forget the device), or failed this time.</summary>
public enum PushOutcome { Delivered, Gone, Failed }

/// <summary>Hands one encrypted push to a device's push service. Tests swap it for one that only records.</summary>
public interface IPushTransport
{
    /// <param name="from">The part it's from; null for Foyer itself.</param>
    /// <param name="key">Which it is on the person's list, so that opening it there or here is the same; null when it isn't on it.</param>
    Task<PushOutcome> SendAsync(PushDeviceEntity device, Notice notice, ModuleInfo? from, string? key, TimeSpan timeToLive, bool urgent, CancellationToken ct);
}

/// <summary>
/// Web Push (RFC 8030) through Lib.Net.Http.WebPush: aes128gcm encryption to the browser's keys (RFC 8291) and a VAPID
/// signature (RFC 8292). Its HttpClient connects only to public addresses (SafeHttp), as the endpoint came from a browser.
/// </summary>
internal sealed class WebPushTransport(HttpClient http, VapidKeys vapid, ILogger<WebPushTransport> log) : IPushTransport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A part's logo, or Foyer's. Drawn by <c>scripts/part-logos.py</c>.</summary>
    internal static string Logo(ModuleInfo? from) => $"{Assets.ShellPath}/icons/{(from is null ? "icon-192" : $"part-{from.Id}")}.png";

    /// <summary>Apple shows the Home Screen app's own icon whatever it's sent (WebKit bug 280162), so there the title says which part it's from, unless it has said so: "A page in Mise".</summary>
    internal static string Title(string endpoint, string title, ModuleInfo? from) =>
        from is not null && title != PageAddress.Title(from) && new Uri(endpoint).IdnHost.EndsWith(".push.apple.com", StringComparison.OrdinalIgnoreCase) ? $"{from.Name} · {title}" : title;

    public async Task<PushOutcome> SendAsync(PushDeviceEntity device, Notice notice, ModuleInfo? from, string? key, TimeSpan timeToLive, bool urgent, CancellationToken ct)
    {
        var keys = await vapid.GetAsync(ct);
        var client = new PushServiceClient(http) { AutoRetryAfter = false };
        var subscription = new PushSubscription { Endpoint = device.Endpoint };
        subscription.SetKey(PushEncryptionKeyName.P256DH, device.P256dh);
        subscription.SetKey(PushEncryptionKeyName.Auth, device.Auth);
        var message = new PushMessage(JsonSerializer.Serialize(new { Title = Title(device.Endpoint, notice.Title, from), notice.Body, Url = notice.Path, notice.Tag, Key = key, Icon = Logo(from), notice.Home }, Json))
        {
            TimeToLive = (int)Math.Clamp(timeToLive.TotalSeconds, 0, 2419200),
            Urgency = urgent ? PushMessageUrgency.High : PushMessageUrgency.Normal,
            // The same tag replaces what's waiting on the push service too (it may only be letters, digits, - and _).
            Topic = new string([.. notice.Tag.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(32)]) is { Length: > 0 } topic ? topic : null,
        };
        using var auth = new VapidAuthentication(keys.PublicKey, keys.PrivateKey) { Subject = keys.Subject };
        try
        {
            await client.RequestPushMessageDeliveryAsync(subscription, message, auth, VapidAuthenticationScheme.Vapid, ct);
            return PushOutcome.Delivered;
        }
        catch (PushServiceClientException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushOutcome.Gone;
        }
        catch (PushServiceClientException e)
        {
            log.LogWarning("Push to {Service} refused: {Status}", PushEndpoints.Service(device.Endpoint), (int)e.StatusCode);
            return PushOutcome.Failed;
        }
        catch (HttpRequestException e)
        {
            log.LogWarning(e, "Push to {Service} failed", PushEndpoints.Service(device.Endpoint));
            return PushOutcome.Failed;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Push to {Service} timed out", PushEndpoints.Service(device.Endpoint));
            return PushOutcome.Failed;
        }
    }
}
