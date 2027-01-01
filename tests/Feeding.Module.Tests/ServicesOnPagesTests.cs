using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Api;
using Feeding.Module.Tests.Api;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Tests;

/// <summary>The weather station and the nursery camera, given on Running Foyer's pages (ADR-0019), against stand-ins.</summary>
public class ServicesOnPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RunBy = "--Foyer:RunBy=test-parent";

    /// <summary>This machine by the address others know it by: a page may not give one that means "myself".</summary>
    private static IPAddress AtHome() => NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).First(a => a.AddressFamily == AddressFamily.InterNetwork && !HomeAddress.IsNever(a));

    private static async Task<(WebApplication Server, string Address)> ServeAsync(string at, Action<WebApplication> map)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var server = builder.Build();
        server.Urls.Add($"http://{at}:0");
        map(server);
        await server.StartAsync(Ct);
        return (server, server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    private static async Task UntilAsync(Func<Task<bool>> met)
    {
        for (var i = 0; i < 300; i++, await Task.Delay(50, Ct)) if (await met()) return;
        Assert.Fail("It didn't happen in time.");
    }

    private static async Task SaveAsync(HttpClient api, string service, object values)
    {
        var answer = await api.PutAsJsonAsync("/v1/running/services/" + service, new { values }, Ct);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The services are of the Foyer that's running, so moving home changes none (ADR-0027). Only whoever runs it is told to look at what stands in the house.</summary>
    [Fact]
    public async Task A_move_leaves_the_services_and_says_which_stand_in_the_house()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, false, RunBy);
        using var api = await app.ApiAsync();
        await SaveAsync(api, "station", new { address = "http://192.168.7.9", channel = "1" });
        async Task<JsonElement> AskAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var answer = await api.SendAsync(request, Ct);
            var said = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, said);
            return JsonDocument.Parse(said).RootElement.Clone();
        }

        const string Station = "/v1/running/services/station";
        var day = DateTime.UtcNow.AddDays(9).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var move = (await AskAsync(HttpMethod.Put, "/v1/moving/plan", new { town = "Fernmere, Queensland", latitude = -27.04, longitude = 152.96, timeZone = "Australia/Brisbane", day })).GetProperty("move");
        var before = (await AskAsync(HttpMethod.Get, Station)).GetRawText();
        await AskAsync(HttpMethod.Post, "/v1/moving:switch", new { id = move.GetProperty("id").GetString(), to = move.GetProperty("to").GetProperty("id").GetString() });
        Assert.Equal(before, (await AskAsync(HttpMethod.Get, Station)).GetRawText());
        async Task<string[]> NeedsAsync() => [.. (await AskAsync(HttpMethod.Get, "/v1/moving")).GetProperty("needs").EnumerateArray().Where(n => n.GetProperty("part").GetString() == "home").Select(n => $"{n.GetProperty("title")} {n.GetProperty("path")} {n.GetProperty("done")}")];
        Assert.Equal(["The weather station /running/services/station False"], await NeedsAsync());
        // Another adult can't open that page, so isn't sent there.
        Assert.DoesNotContain("The weather station", await (await app.SignInAsync("sam")).GetStringAsync("/moving", Ct));
        await SaveAsync(api, "station", new { address = "http://192.168.8.9", channel = "1" });
        Assert.Equal(["The weather station /running/services/station True"], await NeedsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_station_given_on_the_page_is_read_and_can_be_tried(bool split)
    {
        var (station, address) = await ServeAsync(AtHome().ToString(), s => s.MapGet("/get_livedata_info", () =>
            Results.Text("""{"wh25":[{"intemp":"23.4","unit":"C","inhumi":"51%"}],"ch_aisle":[{"channel":"1","name":"Nursery","temp":"70.7","unit":"F","humidity":"48%"}]}""", "application/json")));
        await using var _ = station;
        await using var app = await FeedingApp.StartAsync(containers, null, split, RunBy, "--Ecowitt:PollMinutes=5");
        using var api = await app.ApiAsync();
        Assert.Contains("\"answered\":false", (await (await api.PostAsJsonAsync("/v1/running/services/station:try", new { }, Ct)).Content.ReadAsStringAsync(Ct)).Replace(" ", "", StringComparison.Ordinal));

        await SaveAsync(api, "station", new { address, channel = "1" });
        Assert.Contains("The station answered.", await (await api.PostAsJsonAsync("/v1/running/services/station:try", new { }, Ct)).Content.ReadAsStringAsync(Ct));
        var readings = app.Own.GetRequiredService<RoomReadings>();
        await UntilAsync(async () =>
        {
            await readings.TakeAsync(Ct);
            return (await api.GetAsync<GetRoomResponse>("room")) is { State: RoomState.Ready, Sensor: "Nursery" };
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_camera_given_on_the_page_is_told_to_its_gateway_and_again_when_it_forgets(bool split)
    {
        const string Password = "made-up-camera-word";
        var has = "rtsp://127.0.0.1:1/none";
        var asked = new List<string>();
        var (gateway, control) = await ServeAsync("127.0.0.1", s =>
        {
            s.MapGet("/v3/config/paths/get/nursery", (HttpContext http) =>
            {
                lock (asked) asked.Add(http.Request.Headers.Authorization.ToString());
                return Results.Json(new { name = "nursery", source = has });
            });
            s.MapPatch("/v3/config/paths/patch/nursery", async (HttpContext http) => has = (await http.Request.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString()!);
        });
        await using var _ = gateway;
        await using var app = await FeedingApp.StartAsync(containers, null, split, RunBy, "--Camera:Gateway=" + control + "/nursery/whep", "--Camera:Control=" + control, "--Camera:User=foyer", "--Camera:Password=to-the-gateway");
        using var api = await app.ApiAsync();

        await SaveAsync(api, "camera", new { address = "rtsp://192.0.2.20:554/stream", user = "viewer", password = Password });
        var wanted = $"rtsp://viewer:{Password}@192.0.2.20:554/stream";
        await UntilAsync(() => Task.FromResult(has == wanted));
        lock (asked) Assert.Contains("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("foyer-control:to-the-gateway")), asked);

        // Started again, it has forgotten.
        has = "rtsp://127.0.0.1:1/none";
        await UntilAsync(() => Task.FromResult(has == wanted));

        foreach (var address in new[] { "/v1/running/services/camera", "/v1/running/services", "/v1/running/changes" }) Assert.DoesNotContain(Password, await api.GetStringAsync(address, Ct));
        // Another address needs the password again, and this server itself is no camera.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/v1/running/services/camera", new { values = new { address = "rtsp://192.0.2.21/stream", user = "viewer" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/v1/running/services/camera", new { values = new { address = "rtsp://127.0.0.1/stream" } }, Ct)).StatusCode);

        (await api.DeleteAsync("/v1/running/services/camera", Ct)).EnsureSuccessStatusCode();
        await UntilAsync(() => Task.FromResult(has == "rtsp://127.0.0.1:1/none"));
    }

    [Fact]
    public async Task Trying_a_camera_hears_it_without_giving_it_the_password()
    {
        using var camera = new TcpListener(AtHome(), 0);
        camera.Start();
        var heard = "";
        var listening = Task.Run(async () =>
        {
            using var client = await camera.AcceptTcpClientAsync(Ct);
            var stream = client.GetStream();
            var buffer = new byte[512];
            heard = Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer, Ct));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("RTSP/1.0 200 OK\r\nCSeq: 1\r\n\r\n"), Ct);
        }, Ct);
        await using var app = await FeedingApp.StartAsync(containers, null, RunBy);
        using var api = await app.ApiAsync();
        await SaveAsync(api, "camera", new { address = $"rtsp://{(IPEndPoint)camera.LocalEndpoint}/stream", user = "viewer", password = "made-up-camera-word" });
        Assert.Contains("The camera answered.", await (await api.PostAsJsonAsync("/v1/running/services/camera:try", new { }, Ct)).Content.ReadAsStringAsync(Ct));
        await listening;
        Assert.StartsWith("OPTIONS * RTSP/1.0", heard);
        Assert.DoesNotContain("made-up-camera-word", heard);
    }

    [Fact]
    public async Task The_servers_files_win_over_the_page_for_the_camera_and_can_be_copied_across()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, RunBy, "--Camera:Source=rtsp://viewer:made-up-camera-word@192.0.2.20/stream");
        using var api = await app.ApiAsync();
        var said = await api.GetStringAsync("/v1/running/services/camera", Ct);
        Assert.Contains("FEEDING_CAMERA_SOURCE", said);
        Assert.Contains("rtsp://192.0.2.20", said);
        Assert.DoesNotContain("/stream", said);
        Assert.DoesNotContain("made-up-camera-word", said);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/v1/running/services/camera", new { values = new { address = "rtsp://192.0.2.21/stream" } }, Ct)).StatusCode);
        (await api.PostAsJsonAsync("/v1/running/services/camera:keep", new { }, Ct)).EnsureSuccessStatusCode();
        said = await api.GetStringAsync("/v1/running/services/camera", Ct);
        Assert.Contains("\"kept\":true", said.Replace(" ", "", StringComparison.Ordinal));
        Assert.DoesNotContain("made-up-camera-word", said);
    }
}
