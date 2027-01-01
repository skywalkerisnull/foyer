using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Foyer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Web;

/// <summary>
/// Tells the camera's gateway (mediamtx, on the private network) where the camera is, through its control API. It's asked each round what it has, as it forgets what it was told when it's started again.
/// Nothing is said when neither a page nor the server's files give Foyer the camera's address: the gateway then has what its own container was started with.
/// </summary>
internal sealed class CameraSource(IConfiguration configuration, IHttpClientFactory clients, ILogger<CameraSource> log) : BackgroundService
{
    public const string Client = "camera-control";
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(5);
    private bool lost;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Round);
        do
        {
            try
            {
                await TellAsync(stoppingToken);
                lost = false;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException or UriFormatException or InvalidOperationException or SocketException || (e is OperationCanceledException && !stoppingToken.IsCancellationRequested))
            {
                // Never the exception itself: what was sent has the camera's password in it.
                if (!lost) log.LogWarning("The camera's gateway can't be told where the camera is ({Why}); trying again each round", e.GetType().Name);
                lost = true;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task TellAsync(CancellationToken ct)
    {
        if (configuration["Camera:Source"]?.Trim() is not { Length: > 0 } source || Control() is not { } control) return;
        if (configuration[HomeAddress.FromPage("camera")] == "true" && !await MayBeAsync(source, ct))
        {
            throw new InvalidOperationException("That address isn't one Foyer may name.");
        }

        var client = clients.CreateClient(Client);
        using var asked = await SendAsync(client, HttpMethod.Get, new Uri(control, "v3/config/paths/get/" + Path), null, ct);
        asked.EnsureSuccessStatusCode();
        using var has = JsonDocument.Parse(await asked.Content.ReadAsStringAsync(ct));
        if (has.RootElement.TryGetProperty("source", out var now) && now.GetString() == source) return;
        using var told = await SendAsync(client, HttpMethod.Patch, new Uri(control, "v3/config/paths/patch/" + Path), JsonContent.Create(new { source }), ct);
        told.EnsureSuccessStatusCode();
    }

    /// <summary>The gateway looks the name up itself, so all Foyer can do is look first.</summary>
    private async Task<bool> MayBeAsync(string source, CancellationToken ct)
    {
        // Taken apart as the gateway would, which a password written as it is can defeat a Uri from doing.
        if (HomeAddress.Split(source) is not var (_, origin, _) || !Uri.TryCreate(origin, UriKind.Absolute, out var at)) return false;
        if (at.Port == 1 && IPAddress.TryParse(at.Host, out var none) && IPAddress.IsLoopback(none)) return true; // No camera.
        if (at.Scheme is not ("rtsp" or "rtsps")) return false;
        var addresses = await Dns.GetHostAddressesAsync(at.IdnHost, ct);
        var port = at.Port > 0 ? at.Port : at.Scheme == "rtsps" ? 322 : 554;
        return (await HomeAddress.AllowedAsync(at.IdnHost, port, addresses, HomeAddress.Ours(configuration), ct)).Length == addresses.Length;
    }

    /// <summary>The camera's name at the gateway, from the address its pictures are asked for: <c>…/nursery/whep</c>.</summary>
    private string Path => Uri.TryCreate(configuration.Gateway(), UriKind.Absolute, out var at) && at.Segments is { Length: >= 3 } parts ? parts[^2].TrimEnd('/') : "nursery";

    private Uri? Control() =>
        configuration["Camera:Control"] is { Length: > 0 } said ? new Uri(said.TrimEnd('/') + "/")
        : Uri.TryCreate(configuration.Gateway(), UriKind.Absolute, out var at) ? new UriBuilder(at.Scheme, at.Host, 9997).Uri : null;

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, Uri at, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, at) { Content = content };
        // A name of its own for telling it things, where there is one: what watches can then do nothing else.
        var user = configuration["Camera:ControlUser"] is { Length: > 0 } control ? control : "foyer-control";
        var password = configuration["Camera:ControlPassword"] is { Length: > 0 } own ? own : configuration["Camera:Password"];
        if (password is { Length: > 0 }) request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        return await client.SendAsync(request, ct);
    }
}
