using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Foyer.Host.Infrastructure;

namespace Foyer.Host.Services;

/// <summary>
/// Calls a service with what's in use and says in plain words what came of it. Nothing of anyone's is sent, nothing it answers is repeated, and neither is any error: one might carry what was sent.
/// </summary>
internal sealed class ServiceTries(ServiceStore store, IHttpClientFactory clients, IConfiguration configuration)
{
    public const string Client = "service-try";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);
    private const int Most = 64 * 1024;

    /// <summary>A request from a page's values carries this, so the connection refuses what a page may not name.</summary>
    internal static readonly HttpRequestOptionsKey<bool> FromPage = new("from-page");

    public static bool Can(ServiceKind kind) => kind == ServiceKind.Gateway || kind == ServiceKind.Camera || kind == ServiceKind.Station;

    public async Task<(bool Answered, string Says)> TryAsync(ServiceKind kind, CancellationToken ct)
    {
        var state = await store.StateAsync(kind, ct);
        if (!state.Set) return (false, "It isn't set up.");
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        waiting.CancelAfter(Wait);
        try
        {
            if (kind == ServiceKind.Camera) return await CameraAsync(state, waiting.Token);
            var address = state.Values["address"].TrimEnd('/');
            using var request = new HttpRequestMessage(HttpMethod.Get, address + (kind == ServiceKind.Gateway ? "/v1/models" : "/get_livedata_info"));
            request.Options.Set(FromPage, !state.InFiles);
            if (kind == ServiceKind.Gateway && state.Values["key"] is { Length: > 0 } key) request.Headers.Authorization = new("Bearer", key);
            using var response = await clients.CreateClient(Client).SendAsync(request, waiting.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (false, kind == ServiceKind.Gateway ? "It answered, but didn't take the key." : "It answered, but wouldn't say anything.");
            if (!response.IsSuccessStatusCode) return (false, "Something answered at that address, but not as it should.");
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(waiting.Token), cancellationToken: waiting.Token);
            if (kind == ServiceKind.Station) return (true, "The station answered.");
            var there = body.RootElement.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("id").GetString()).ToHashSet(StringComparer.Ordinal);
            var missing = state.Values.Models.Select(m => m.Alias).Where(a => !there.Contains(a)).ToList();
            return missing.Count == 0 ? (true, "It answered, and has every model listed here.") : (false, $"It answered, but this key has no model there called {string.Join(" or ", missing)}.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or JsonException or InvalidOperationException or KeyNotFoundException or UriFormatException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return (false, e is JsonException or InvalidOperationException or KeyNotFoundException ? "Something answered at that address, but not as it should." : "No answer. Check the address, and that it's switched on.");
        }
    }

    /// <summary>Asks the camera what it can do, which any camera says before it asks who's there. So the password isn't sent, and isn't tried.</summary>
    private async Task<(bool, string)> CameraAsync(ServiceState state, CancellationToken ct)
    {
        if (!Uri.TryCreate(state.Values["address"], UriKind.Absolute, out var address)) return (false, "Foyer can't read that address well enough to try it.");
        var port = address.Port > 0 ? address.Port : address.Scheme == "rtsps" ? 322 : 554;
        WayOut.Home("service-try, a camera");
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        var addresses = await Dns.GetHostAddressesAsync(address.IdnHost, ct);
        if (!state.InFiles) addresses = await HomeAddress.AllowedAsync(address.IdnHost, port, addresses, HomeAddress.Ours(configuration), ct);
        if (addresses.Length == 0) return (false, "Foyer can't call that address.");
        await socket.ConnectAsync(addresses, port, ct);
        const string Heard = "The camera answered. Its name and password are tried when somebody watches.";
        if (address.Scheme == "rtsps") return (true, Heard);
        await using var stream = new NetworkStream(socket);
        await stream.WriteAsync(Encoding.ASCII.GetBytes("OPTIONS * RTSP/1.0\r\nCSeq: 1\r\n\r\n"), ct);
        var start = new byte[5];
        await stream.ReadExactlyAsync(start, ct);
        return Encoding.ASCII.GetString(start) == "RTSP/" ? (true, Heard) : (false, "Something answered at that address, but it isn't a camera's stream.");
    }
}

internal static class ServiceTriesSetup
{
    public static void AddServiceTries(this IServiceCollection services)
    {
        services.AddScoped<ServiceTries>();
        // Straight to the one address, with a key in hand: nowhere it says to go next.
        services.AddHttpClient(ServiceTries.Client, c => (c.Timeout, c.MaxResponseContentBufferSize) = (TimeSpan.FromSeconds(15), 512 * 1024))
            .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false, PooledConnectionLifetime = TimeSpan.Zero,
                ConnectCallback = (context, ct) => HomeAddress.Connect(() => context.InitialRequestMessage.Options.TryGetValue(ServiceTries.FromPage, out var page) && page, () => HomeAddress.Ours(sp.GetRequiredService<IConfiguration>()))(context, ct),
            })
            .RemoveAllLoggers();
    }
}
