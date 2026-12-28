using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Host.Home;

namespace Foyer.Host.Connections;

/// <summary>Home Assistant's REST API, at the one address an adult gave, with the token they made there.</summary>
internal sealed partial class HomeAssistantLink(IHttpClientFactory clients, ConnectionStore store, ISettings settings, ILogger<HomeAssistantLink> log) : IHomeAssistant
{
    public const string Client = "home-assistant";
    private const string Config = "api/config", States = "api/states", History = "api/history/period/";

    /// <summary>The one service Foyer may call: it answers with a forecast and changes nothing.</summary>
    internal const string Forecasts = "api/services/weather/get_forecasts?return_response";

    /// <summary>A large house has a few thousand things, and a day of a busy sensor is long.</summary>

    public async Task<bool> IsConnectedAsync(CancellationToken ct = default) => await store.FindAsync(ConnectionStore.HomeAssistant, null, ct) is { State: not ConnectionEntity.NeedsAgain };

    public async Task<HouseState?> StateAsync(string entity, CancellationToken ct = default)
    {
        if (!Entity().IsMatch(entity)) return null;
        return await QuietlyAsync<HouseState?>(async connection =>
        {
            using var answer = await SendAsync(connection.Address!, store.SecretOf(connection), HttpMethod.Get, "api/states/" + entity, null, ct);
            if (answer is null) return null;
            // Integrations of every kind fill these in: one that's odd is one that can't be said.
            return Text(answer.RootElement, "state") is { } state && DateTimeOffset.TryParse(Text(answer.RootElement, "last_changed"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var changed)
                ? new HouseState(entity, state, answer.RootElement.TryGetProperty("attributes", out var about) ? Text(about, "unit_of_measurement") : null, changed) : null;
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

    // For the weather, which says why there's nothing. These throw when Home Assistant can't be used, and give null when it has no such thing.
    public Task<JsonDocument?> ConfigAsync(CancellationToken ct) => LoudlyAsync(HttpMethod.Get, Config, null, ct);
    public Task<JsonDocument?> StatesAsync(CancellationToken ct) => LoudlyAsync(HttpMethod.Get, States, null, ct);
    public Task<JsonDocument?> AboutAsync(string entity, CancellationToken ct) => IsEntity(entity) ? LoudlyAsync(HttpMethod.Get, $"{States}/{entity}", null, ct) : Task.FromResult<JsonDocument?>(null);

    /// <summary>Every state of a sensor since a moment, up to a day on, and the one it was in then.</summary>
    public Task<JsonDocument?> HistoryAsync(string sensor, DateTimeOffset from, CancellationToken ct) => !IsEntity(sensor) ? Task.FromResult<JsonDocument?>(null) :
        LoudlyAsync(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"{History}{from.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}?filter_entity_id={sensor}&minimal_response&no_attributes&significant_changes_only=0"), null, ct);

    /// <summary>A weather entity's forecast, "hourly" or "daily". Null for one without that kind.</summary>
    public Task<JsonDocument?> ForecastAsync(string weather, string type, CancellationToken ct) => LoudlyAsync(HttpMethod.Post, Forecasts, () => JsonContent.Create(new Dictionary<string, string> { ["entity_id"] = weather, ["type"] = type }), ct);

    public static bool IsEntity(string id) => Entity().IsMatch(id);

    private async Task<JsonDocument?> LoudlyAsync(HttpMethod method, string path, Func<HttpContent>? body, CancellationToken ct)
    {
        var connection = await store.FindAsync(ConnectionStore.HomeAssistant, null, ct) ?? throw new ConnectionException("Home Assistant isn't connected.", onlyThis: true);
        if (connection.State == ConnectionEntity.NeedsAgain) throw new ConnectionException("Home Assistant didn't accept the token.", again: true);
        return await store.UseAsync(connection, () => SendAsync(connection.Address!, store.SecretOf(connection), method, path, body?.Invoke(), ct));
    }

    /// <summary>Foyer reads, says what's happened in Foyer, and asks for a forecast. Nothing else is ever sent, so it never switches anything on or off (ADR-0009).</summary>
    internal static bool MaySend(HttpMethod method, string path) => method == HttpMethod.Get || (method == HttpMethod.Post && (path == Forecasts || Told().IsMatch(path)));

    /// <summary>Whether it answers there with that token, and what the house is called.</summary>
    public async Task<string> TryAsync(string address, string token, CancellationToken ct)
    {
        using var answer = await SendAsync(address, token, HttpMethod.Get, Config, null, ct) ?? throw NotThere();
        return Text(answer.RootElement, "version") is not null && Text(answer.RootElement, "location_name") is { } name ? name.Length > 0 ? name : "Home" : throw NotThere();
    }

    /// <summary>One answer for everything that isn't it, so this can't be used to learn what else is on the network.</summary>
    private static ConnectionException NotThere() => new("Foyer couldn't find Home Assistant at that address.");

    private static string? Text(JsonElement from, string name) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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

    /// <summary>Null when it has no such thing, or whoever made the token may not do that there.</summary>
    private async Task<JsonDocument?> SendAsync(string address, string token, HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        if (!MaySend(method, path)) throw new ArgumentException("Foyer never asks that of Home Assistant.", nameof(path));
        using var http = clients.CreateClient(Client);
        if (path == States || path.StartsWith(History, StringComparison.Ordinal)) http.MaxResponseContentBufferSize = settings.Get(ServerSettings.HouseListSize);
        using var request = new HttpRequestMessage(method, new Uri(new Uri(address), path)) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && path != Config)
            {
                // Home Assistant says this of a good token too, for what its user may not see or do. Whether the token is good, its settings say.
                (await SendAsync(address, token, HttpMethod.Get, Config, null, ct))?.Dispose();
                log.LogInformation("Home Assistant's token is good, but not for this: it wants an administrator's.");
                return null;
            }

            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => throw new ConnectionException("Home Assistant didn't accept the token.", again: true),
                HttpStatusCode.NotFound => null,
                // It's there, and that weather has no such forecast.
                HttpStatusCode.BadRequest or HttpStatusCode.InternalServerError when path == Forecasts => null,
                HttpStatusCode.OK or HttpStatusCode.Created => JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)),
                _ => throw NotThere(),
            };
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException)
        {
            throw new ConnectionException("The certificate at that address isn't one Foyer can trust.");
        }
        catch (HttpRequestException ex) when (ex.InnerException is NotThereException not)
        {
            throw new ConnectionException(not.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            // InvalidOperationException: letters in an encoding nobody knows.
            throw NotThere();
        }
    }

    /// <summary>
    /// The only door from Foyer to the home network. Never this container itself, nor where a cloud keeps its keys; and over plain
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
        if (Ours().Contains(address)) return false;
        if (SafeHttp.IsPublic(address)) return !plain;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            : (b[0] & 0xFE) == 0xFC;
    }

    /// <summary>This container, and the machine it's on as seen from here.</summary>
    private static HashSet<IPAddress> Ours()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces().Select(n => n.GetIPProperties()).SelectMany(p => p.UnicastAddresses.Select(a => a.Address).Concat(p.GatewayAddresses.Select(g => g.Address)))];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private sealed class NotThereException(string message) : IOException(message);

    [GeneratedRegex("^[a-z0-9_]{1,60}\\.[a-z0-9_]{1,180}$")]
    private static partial Regex Entity();

    [GeneratedRegex("^api/events/foyer_[a-z][a-z_]{1,60}\\z")]
    private static partial Regex Told();

    [GeneratedRegex("^[a-z][a-z_]{1,60}$")]
    private static partial Regex What();
}
