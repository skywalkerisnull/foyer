using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public class RoomTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ReadAsync(FeedingApp app, double minutesAgo, decimal c, int channel = 1)
    {
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        db.Add(new EnvironmentReading { RecordedAt = DateTime.UtcNow.AddMinutes(-minutesAgo), Channel = channel, SensorName = channel == 1 ? "Nursery" : "Shed", TemperatureCelsius = c, HumidityPercent = 48 });
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Without_a_sensor_theres_nothing_about_a_room()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await ReadAsync(app, 1, 20);
        using var api = await app.ApiAsync();
        Assert.Equal(new GetRoomResponse { State = RoomState.NoSensor }, await api.GetAsync<GetRoomResponse>("room"));
        var browser = await app.SignInAsync("sam");
        Assert.DoesNotContain("id=\"room\"", await browser.PageAsync("/feeding/today"));
    }

    [Fact]
    public async Task The_latest_of_the_babys_own_sensor_is_shown_in_words()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:NurseryChannel=1");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        Assert.Equal(RoomState.NoReading, (await api.GetAsync<GetRoomResponse>("room")).State);
        Assert.Contains("Nothing from the sensor yet", await browser.PageAsync("/feeding/today"));
        Assert.Contains("href=\"/feeding/charts/nursery\"", await browser.PageAsync("/feeding/camera"));
        await ReadAsync(app, 0, 9, channel: 2);
        // Hours old, it says nothing of now.
        await ReadAsync(app, 95, 27.3m);
        Assert.Equal((RoomState.Old, 27.3), (await api.GetAsync<GetRoomResponse>("room")) is var old ? (old.State, old.TemperatureC) : default);
        var said = await browser.PageAsync("/feeding/today");
        Assert.Contains("No reading for", said);
        Assert.DoesNotContain("Too warm", said);

        var minutes = 20.0;
        foreach (var (c, band) in new[] { (15.9m, "Cool"), (16m, "Comfortable"), (21.9m, "Comfortable"), (22m, "Warm"), (24.9m, "Warm"), (25m, "Too warm") })
        {
            await ReadAsync(app, minutes -= 2, c);
            var room = await api.GetAsync<GetRoomResponse>("room");
            Assert.Equal((RoomState.Ready, "Nursery", (double)c, 48), (room.State, room.Sensor, room.TemperatureC, room.HumidityPercent));
            using var piece = await browser.PieceAsync(HttpMethod.Get, "/feeding/room?tile=true", "/feeding/today");
            // Its own place and not the whole page, which is where the shell's pages go.
            Assert.Contains("hx-target=\"this\"", await browser.PageAsync("/feeding/today"));
            var text = WebUtility.HtmlDecode(await piece.Content.ReadAsStringAsync(Ct));
            Assert.Contains($"{(double)c:0.0} °C", text);
            Assert.Contains($">{band}<", text);
        }
    }
}
