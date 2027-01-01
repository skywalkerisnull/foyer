using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Tests;

/// <summary>What a review of the camera and station given on pages found, each held here.</summary>
public class ServicesReviewTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RunBy = "--Foyer:RunBy=test-parent", None = "rtsp://127.0.0.1:1/none";
    private const string Camera = "/v1/running/services/camera";

    private sealed class Control : IAsyncDisposable
    {
        private WebApplication app = null!;
        public string Has = None, Address = "";
        public string? Asked;

        public static async Task<Control> StartAsync()
        {
            var c = new Control();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            c.app = builder.Build();
            c.app.Urls.Add("http://127.0.0.1:0");
            c.app.MapGet("/v3/config/paths/get/nursery", (HttpContext http) =>
            {
                c.Asked = http.Request.Headers.Authorization;
                return Results.Json(new { name = "nursery", source = c.Has });
            });
            c.app.MapPatch("/v3/config/paths/patch/nursery", async (HttpContext http) => c.Has = (await http.Request.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString()!);
            await c.app.StartAsync(Ct);
            c.Address = c.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return c;
        }

        public string[] Settings => ["--Camera:Gateway=" + Address + "/nursery/whep", "--Camera:Control=" + Address, "--Camera:User=foyer", "--Camera:Password=to-the-gateway"];

        public async Task UntilAsync(string wanted)
        {
            for (var i = 0; i < 300 && Has != wanted; i++) await Task.Delay(50, Ct);
            Assert.Equal(wanted, Has);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    /// <summary>Addresses as people write them, which not everything can read.</summary>
    [Theory]
    [InlineData("rtsp://viewer:word-p@ss@192.0.2.20/stream")]
    [InlineData("rtsp://192.0.2.20/word-path?password=word-query")]
    public async Task A_camera_in_the_files_is_never_shown_past_where_it_is_and_is_kept_exactly(string source)
    {
        await using var gateway = await Control.StartAsync();
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        string[] keys = ["--DataProtection:KeysPath=" + carried];
        string database;
        await using (var first = await FeedingApp.StartAsync(containers, null, [RunBy, "--Camera:Source=" + source, .. gateway.Settings, .. keys]))
        {
            database = first.Database;
            using var api = await first.ApiAsync();
            var browser = await first.SignInAsync("sam");
            foreach (var said in new[] { await api.GetStringAsync(Camera, Ct), await api.GetStringAsync("/v1/running/services", Ct) }) Assert.DoesNotContain("word-", said);
            await gateway.UntilAsync(source);
            var kept = await api.PostAsJsonAsync(Camera + ":keep", new { }, Ct);
            Assert.True(kept.IsSuccessStatusCode, await kept.Content.ReadAsStringAsync(Ct));
            Assert.DoesNotContain("word-", await api.GetStringAsync(Camera, Ct));
        }

        gateway.Has = None;
        await using var second = await FeedingApp.StartAsync(containers, database, [RunBy, .. gateway.Settings, .. keys]);
        await gateway.UntilAsync(source);
        using var after = await second.ApiAsync();
        Assert.DoesNotContain("word-", await after.GetStringAsync(Camera, Ct));
        Directory.Delete(carried, true);
    }

    [Fact]
    public async Task A_pasted_address_is_taken_apart_and_its_path_is_not_shown_again()
    {
        await using var gateway = await Control.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [RunBy, .. gateway.Settings]);
        using var api = await app.ApiAsync();
        async Task<HttpResponseMessage> SaveAsync(object values) => await api.PutAsJsonAsync(Camera, new { values }, Ct);

        (await SaveAsync(new { address = "rtsp://viewer:word-p@ss@192.0.2.20:8554/word-path?token=word-query" })).EnsureSuccessStatusCode();
        var said = await api.GetStringAsync(Camera, Ct);
        Assert.DoesNotContain("word-", said);
        Assert.Contains("rtsp://192.0.2.20:8554", said);
        Assert.Contains("viewer", said);
        await gateway.UntilAsync("rtsp://viewer:word-p%40ss@192.0.2.20:8554/word-path?token=word-query");

        // Sent back as it's shown, everything stays.
        (await SaveAsync(new { address = "rtsp://192.0.2.20:8554", user = "other" })).EnsureSuccessStatusCode();
        await gateway.UntilAsync("rtsp://other:word-p%40ss@192.0.2.20:8554/word-path?token=word-query");
        // Another stream on it is another address.
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(new { address = "rtsp://192.0.2.20:8554/another", user = "other" })).StatusCode);
    }

    [Fact]
    public async Task The_control_api_has_a_name_of_its_own()
    {
        await using var gateway = await Control.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [RunBy, "--Camera:Source=rtsp://192.0.2.20/stream", "--Camera:ControlUser=foyer-control", "--Camera:ControlPassword=another-word", .. gateway.Settings]);
        await gateway.UntilAsync("rtsp://192.0.2.20/stream");
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("foyer-control:another-word")), gateway.Asked);
    }

    [Fact]
    public async Task A_station_turned_off_in_the_files_is_kept_turned_off()
    {
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        string[] keys = ["--DataProtection:KeysPath=" + carried];
        string database;
        await using (var first = await FeedingApp.StartAsync(containers, null, [RunBy, "--Ecowitt:Enabled=false", "--Ecowitt:BaseUrl=http://192.0.2.30", .. keys]))
        {
            database = first.Database;
            using var api = await first.ApiAsync();
            (await api.PostAsJsonAsync("/v1/running/services/station:keep", new { }, Ct)).EnsureSuccessStatusCode();
        }

        await using var second = await FeedingApp.StartAsync(containers, database, [RunBy, .. keys]);
        Assert.Equal("false", second.Own.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Ecowitt:Enabled"], ignoreCase: true);
        Directory.Delete(carried, true);
    }

    [Theory]
    [InlineData("camera", "source", "rtsp://127.0.0.1:8554/made-up")]
    [InlineData("camera", "source", "rtsp://postgres:8554/made-up")]
    [InlineData("camera", "off", "true")]
    [InlineData("camera", "made_up_field", "x")]
    [InlineData("station", "source", "rtsp://127.0.0.1:8554/made-up")]
    [InlineData("station", "off", "true")]
    [InlineData("station", "made_up_field", "x")]
    public async Task Only_a_services_own_fields_can_be_given(string service, string field, string value)
    {
        await using var gateway = await Control.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [RunBy, .. gateway.Settings]);
        using var api = await app.ApiAsync();
        var values = new Dictionary<string, string> { ["address"] = service == "camera" ? "rtsp://192.0.2.20/stream" : "http://192.0.2.30" };
        values[field] = value;
        var answer = await api.PutAsJsonAsync("/v1/running/services/" + service, new { values }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains(field, await answer.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain("\"kept\":true", (await api.GetStringAsync("/v1/running/services/" + service, Ct)).Replace(" ", "", StringComparison.Ordinal));
        Assert.Equal(None, gateway.Has);
    }

    /// <summary>The files' own source, kept exactly: it stays while the form is sent back as it was, and goes once another address is given.</summary>
    [Fact]
    public async Task A_kept_source_stays_until_another_address_is_given()
    {
        await using var gateway = await Control.StartAsync();
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        string[] keys = ["--DataProtection:KeysPath=" + carried];
        const string Source = "rtsp://viewer:word%2Dkept@192.0.2.20/word-path";
        string database;
        await using (var first = await FeedingApp.StartAsync(containers, null, [RunBy, "--Camera:Source=" + Source, .. gateway.Settings, .. keys]))
        {
            database = first.Database;
            using var api = await first.ApiAsync();
            (await api.PostAsJsonAsync(Camera + ":keep", new { }, Ct)).EnsureSuccessStatusCode();
        }

        await using var second = await FeedingApp.StartAsync(containers, database, [RunBy, .. gateway.Settings, .. keys]);
        using var after = await second.ApiAsync();
        (await after.PutAsJsonAsync(Camera, new { values = new { address = "rtsp://192.0.2.20", user = "viewer" } }, Ct)).EnsureSuccessStatusCode();
        await gateway.UntilAsync(Source);
        (await after.PutAsJsonAsync(Camera, new { values = new { address = "rtsp://192.0.2.21/other", user = "viewer", password = "new-word" } }, Ct)).EnsureSuccessStatusCode();
        await gateway.UntilAsync("rtsp://viewer:new-word@192.0.2.21/other");
        Directory.Delete(carried, true);
    }

    /// <summary>Where it leads can't be told for certain, so it can't be looked over, and isn't copied.</summary>
    [Theory]
    [InlineData("rtsp://viewer:word-a#b@192.0.2.20/stream")]
    [InlineData("rtsp://viewer:word-a?b@192.0.2.20/stream")]
    [InlineData("rtsp://viewer:word-a/b@192.0.2.20/stream")]
    [InlineData("rtsp://viewer:12/word-3@192.0.2.20/stream")]
    public async Task A_camera_in_the_files_that_cant_be_taken_apart_is_used_but_not_copied(string source)
    {
        await using var gateway = await Control.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [RunBy, "--Camera:Source=" + source, .. gateway.Settings]);
        using var api = await app.ApiAsync();
        Assert.DoesNotContain("word-", await api.GetStringAsync(Camera, Ct));
        await gateway.UntilAsync(source);
        var kept = await api.PostAsJsonAsync(Camera + ":keep", new { }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, kept.StatusCode);
        Assert.DoesNotContain("word-", await kept.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_camera_copied_across_is_looked_at_again_each_time_its_told()
    {
        await using var gateway = await Control.StartAsync();
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        string[] keys = ["--DataProtection:KeysPath=" + carried];
        string database;
        await using (var first = await FeedingApp.StartAsync(containers, null, [RunBy, "--Camera:Source=rtsp://192.0.2.5/stream", .. gateway.Settings, .. keys]))
        {
            database = first.Database;
            using var api = await first.ApiAsync();
            (await api.PostAsJsonAsync(Camera + ":keep", new { }, Ct)).EnsureSuccessStatusCode();
        }

        gateway.Has = None;
        // The address has since become one of Foyer's own.
        await using var second = await FeedingApp.StartAsync(containers, database, [RunBy, "--Self:FrontUrl=http://192.0.2.5:8080/", .. gateway.Settings, .. keys]);
        await Task.Delay(7000, Ct);
        Assert.Equal(None, gateway.Has);
        Directory.Delete(carried, true);
    }

    [Fact]
    public async Task A_whole_address_pasted_without_a_path_has_none()
    {
        await using var gateway = await Control.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [RunBy, .. gateway.Settings]);
        using var api = await app.ApiAsync();
        (await api.PutAsJsonAsync(Camera, new { values = new { address = "rtsp://viewer:one-word@192.0.2.20/old-path" } }, Ct)).EnsureSuccessStatusCode();
        await gateway.UntilAsync("rtsp://viewer:one-word@192.0.2.20/old-path");
        (await api.PutAsJsonAsync(Camera, new { values = new { address = "rtsp://viewer:two-word@192.0.2.20" } }, Ct)).EnsureSuccessStatusCode();
        await gateway.UntilAsync("rtsp://viewer:two-word@192.0.2.20");
    }

    [Fact]
    public async Task The_control_api_is_told_as_foyer_control_unless_another_is_named()
    {
        await using var gateway = await Control.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [RunBy, "--Camera:Source=rtsp://192.0.2.20/stream", .. gateway.Settings]);
        await gateway.UntilAsync("rtsp://192.0.2.20/stream");
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("foyer-control:to-the-gateway")), gateway.Asked);
    }
}
