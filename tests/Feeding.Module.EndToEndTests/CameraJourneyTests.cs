using System.Net.Http.Json;
using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Module.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class CameraJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task The_camera_and_the_room(bool script, int width, bool dark)
    {
        await using var gateway = await CameraGateway.StartAsync();
        gateway.Answer = 404; // The camera is unplugged.
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1", "--Camera:Gateway=" + gateway.Address);
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.Add(new EnvironmentReading { RecordedAt = DateTime.UtcNow.AddMinutes(-3), Channel = 1, SensorName = "Nursery", TemperatureCelsius = 20.4m, HumidityPercent = 48 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        visit.Failing = "/feeding/camera/whep";
        var page = visit.Page;
        await Expect(page.Locator("#room")).ToContainTextAsync("20.4 °C");
        await page.GotoAsync($"{app.Address}feeding/camera");
        await Expect(page.Locator("[data-said]")).ToHaveTextAsync(script ? "The camera isn't answering. Trying again." : "The camera needs JavaScript.");
        await visit.LooksRightAsync(Named("camera", script, width));
        if (!script) return;
        // Left: it stops asking.
        await ToChartsAsync(page, width);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Charts", Level = 1 })).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(2000);
        var asked = gateway.Asked.Count;
        await page.WaitForTimeoutAsync(5000);
        Assert.Equal(asked, gateway.Asked.Count);
    }

    /// <summary>A sign-in lasts about an hour, and a night is longer. The picture here is drawn by the page, as there's no camera to send one.</summary>
    [Theory, InlineData(null), InlineData("part"), InlineData("permission")]
    public async Task When_the_sign_in_ends_the_picture_comes_back_and_when_its_taken_away_it_doesnt(string? taken)
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Camera:Gateway=" + gateway.Address);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false, DateTime.UtcNow);
        visit.Failing = "/feeding/";
        var page = visit.Page;
        await page.AddInitScriptAsync("""
            window.RTCPeerConnection = class {
              iceGatheringState = 'complete'; localDescription = { sdp: 'v=0 offer' };
              addTransceiver() { } addEventListener() { } close() { } async createOffer() { return {}; } async setLocalDescription() { }
              async setRemoteDescription() { this.ontrack({ streams: [document.createElement('canvas').captureStream(5)] }); }
            };
            delete HTMLVideoElement.prototype.requestVideoFrameCallback; // as in a browser that can't say when one is drawn
            const began = Date.now();
            Object.defineProperty(HTMLMediaElement.prototype, 'currentTime', { get: () => (Date.now() - began) / 1000 });
            Object.defineProperty(HTMLMediaElement.prototype, 'paused', { get: () => false });
            HTMLMediaElement.prototype.play = async () => { };
            """);
        await page.GotoAsync(app.Address + "feeding/camera");
        async Task LiveAsync()
        {
            await Expect(page.Locator("[data-camera]")).ToBeVisibleAsync();
            for (var tries = 0; tries < 20 && await page.Locator("[data-said]").InnerTextAsync() != "Live"; tries++) await page.Clock.RunForAsync(2_000);
            await Expect(page.Locator("[data-said]")).ToHaveTextAsync("Live");
        }

        // The servers look at who may see what every so often, not at once.
        async Task GoneAsync()
        {
            for (var tries = 0; tries < 100 && (await (await page.Context.APIRequest.GetAsync(app.Address + "feeding/camera")).TextAsync()).Contains("data-camera", StringComparison.Ordinal); tries++)
                await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        await LiveAsync();
        await page.Clock.RunForAsync(31_000);
        await Expect(page.Locator("[data-said]")).ToHaveTextAsync("Live");
        await page.EvaluateAsync("() => { window.before = true; }");
        if (taken == "permission")
        {
            using var api = await app.ApiAsync();
            var people = (await api.GetFromJsonAsync<System.Text.Json.JsonElement>("/v1/people", TestContext.Current.CancellationToken)).GetProperty("people").EnumerateArray();
            var sam = people.Single(p => string.Equals(p.GetProperty("name").GetString(), "sam", StringComparison.OrdinalIgnoreCase)).GetProperty("id").GetString();
            using var changed = await api.PatchAsJsonAsync($"/v1/people/{sam}/access", new { changes = new Dictionary<string, bool> { ["feeding.camera"] = false } }, TestContext.Current.CancellationToken);
            Assert.True(changed.IsSuccessStatusCode);
            await GoneAsync();
        }
        else if (taken == "part")
        {
            await using var data = Npgsql.NpgsqlDataSource.Create(app.Database);
            await using var off = data.CreateCommand("UPDATE home.parts SET is_on = false WHERE id = 'feeding'");
            await off.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            await GoneAsync();
        }
        else
        {
            await page.Context.ClearCookiesAsync();
        }

        await page.Clock.RunForAsync(31_000);
        await page.WaitForFunctionAsync("() => !window.before");
        if (taken is not null)
        {
            await Expect(page.Locator("[data-camera]")).ToHaveCountAsync(0);
            return;
        }

        // Entra knows them and says nothing. This one asks who it is.
        await page.Locator("input[name=username]").FillAsync("sam");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page).ToHaveURLAsync(app.Address + "feeding/camera");
        await LiveAsync();
    }

    [Fact]
    public async Task The_rooms_next_reading_takes_only_its_own_place()
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1", "--Camera:Gateway=http://127.0.0.1:9/nursery/whep");
        async Task ReadAsync(decimal degrees)
        {
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
            db.Add(new EnvironmentReading { RecordedAt = DateTime.UtcNow, Channel = 1, SensorName = "Nursery", TemperatureCelsius = degrees, HumidityPercent = 48 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await ReadAsync(20.4m);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false, DateTime.UtcNow);
        var page = visit.Page;
        await Expect(page.Locator("#room")).ToContainTextAsync("20.4 °C");
        await ReadAsync(21.7m);
        // Today fetching itself just before may put the older reading back, until the next is asked for.
        for (var round = 0; round < 3 && !(await page.Locator("#room").InnerTextAsync()).Contains("21.7", StringComparison.Ordinal); round++)
        {
            await page.Clock.FastForwardAsync(301_000);
            await page.WaitForLoadStateAsync(Microsoft.Playwright.LoadState.NetworkIdle);
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        await Expect(page.Locator("#room")).ToContainTextAsync("21.7 °C");
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        await Expect(page.Locator("nav.tabs")).ToBeVisibleAsync();
    }
}
