using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Data;

namespace Foyer.Host.Connections;

/// <summary>Home Assistant's REST API, at the one address an adult gave, with the token they made there.</summary>
internal sealed partial class HomeAssistantLink(IHttpClientFactory clients, ConnectionStore store, ILogger<HomeAssistantLink> log) : IHomeAssistant
{
    public const string Client = "home-assistant";

    public async Task<bool> IsConnectedAsync(CancellationToken ct = default) => await store.FindAsync(ConnectionStore.HomeAssistant, null, ct) is { State: not ConnectionEntity.NeedsAgain };

    public async Task<HouseState?> StateAsync(string entity, CancellationToken ct = default)
    {
        if (!Entity().IsMatch(entity)) return null;
        return await QuietlyAsync<HouseState?>(async connection =>
        {
            using var answer = await SendAsync(connection.Address!, store.SecretOf(connection), HttpMethod.Get, "api/states/" + entity, null, ct);
            if (answer is null) return null;
            var state = answer.RootElement;
            return new HouseState(entity, state.GetProperty("state").GetString() ?? "",
                state.TryGetProperty("attributes", out var about) && about.TryGetProperty("unit_of_measurement", out var unit) ? unit.GetString() : null,
                state.GetProperty("last_changed").GetDateTimeOffset());
        }, null, ct);
    }

    public Task<bool> TellAsync(string what, IReadOnlyDictionary<string, string> about, CancellationToken ct = default)
    {
        if (!What().IsMatch(what)) throw new ArgumentException("Small letters and underscores only.", nameof(what));
        return QuietlyAsync(async connection =>
        {
            using var answer = await SendAsync(connection.Address!, store.SecretOf(connection), HttpMethod.Post, "api/events/foyer_" + what, JsonContent.Create(about), ct);
            return answer is not null;
        }, false, ct);
    }

    /// <summary>Whether it answers there with that token, and what the house is called.</summary>
    public async Task<string> TryAsync(string address, string token, CancellationToken ct)
    {
        using var answer = await SendAsync(address, token, HttpMethod.Get, "api/config", null, ct) ?? throw NotOne();
        return answer.RootElement.TryGetProperty("version", out _) && answer.RootElement.TryGetProperty("location_name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString() is { Length: > 0 } called ? called : "Home" : throw NotOne();
        static ConnectionException NotOne() => new("Something answered there, but it isn't Home Assistant.");
    }

    public Task CheckAsync(ConnectionEntity connection, CancellationToken ct) => store.UseAsync(connection, () => TryAsync(connection.Address!, store.SecretOf(connection), ct));

    /// <summary>The address as it's kept, or null when it can't be one.</summary>
    public static string? Read(string address)
    {
        var said = address.Trim();
        if (said.Length is 0 or > 200) return null;
        if (!said.Contains("://", StringComparison.Ordinal)) said = "http://" + said;
        return Uri.TryCreate(said, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Host.Length > 0 ? uri.GetLeftPart(UriPartial.Authority) + "/" : null;
    }

    private async Task<T> QuietlyAsync<T>(Func<ConnectionEntity, Task<T>> use, T otherwise, CancellationToken ct)
    {
        if (await store.FindAsync(ConnectionStore.HomeAssistant, null, ct) is not { State: not ConnectionEntity.NeedsAgain } connection) return otherwise;
        try
        {
            return await store.UseAsync(connection, () => use(connection));
        }
        catch (ConnectionException ex)
        {
            log.LogInformation("Home Assistant couldn't be used: {Why}", ex.Message);
            return otherwise;
        }
    }

    /// <summary>Null when it has no such thing.</summary>
    private async Task<JsonDocument?> SendAsync(string address, string token, HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        using var http = clients.CreateClient(Client);
        using var request = new HttpRequestMessage(method, new Uri(new Uri(address), path)) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.SendAsync(request, ct);
            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => throw new ConnectionException("Home Assistant didn't accept the token.", again: true),
                HttpStatusCode.NotFound => null,
                HttpStatusCode.OK or HttpStatusCode.Created => JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)),
                _ => throw new ConnectionException("Home Assistant answered, but not as expected."),
            };
        }
        catch (JsonException)
        {
            throw new ConnectionException("Something answered there, but it isn't Home Assistant.");
        }
        catch (HttpRequestException ex) when (ex.InnerException is NotThereException not)
        {
            throw new ConnectionException(not.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ConnectionException("Home Assistant isn't answering at that address.");
        }
    }

    /// <summary>
    /// The only door from Foyer to the home network. Never this machine or container itself, nor where a cloud keeps its keys; and over plain
    /// http only within the house, since the token goes with it.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (context, ct) =>
        {
            var plain = context.InitialRequestMessage.RequestUri!.Scheme == "http";
            var all = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var allowed = all.Where(a => MayReach(a, plain)).ToArray();
            if (allowed.Length == 0)
            {
                throw new NotThereException(plain && all.Any(SafeHttp.IsPublic) ? "That's outside the house, so the address has to start with https." : "Foyer can't use that address. Give Home Assistant's own on the home network.");
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    internal static bool MayReach(IPAddress address, bool plain)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (SafeHttp.IsPublic(address)) return !plain;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            : (b[0] & 0xFE) == 0xFC;
    }

    private sealed class NotThereException(string message) : IOException(message);

    [GeneratedRegex("^[a-z0-9_]{1,60}\\.[a-z0-9_]{1,180}$")]
    private static partial Regex Entity();

    [GeneratedRegex("^[a-z][a-z_]{1,60}$")]
    private static partial Regex What();
}
