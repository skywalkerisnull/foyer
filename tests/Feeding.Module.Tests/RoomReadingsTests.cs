using Feeding.Contracts.V1;
using Feeding.Module.Api;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Feeding.Module.Tests;

public class RoomReadingsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(WebApplication Server, string Address)> SensorAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var server = builder.Build();
        server.Urls.Add("http://127.0.0.1:0");
        server.MapGet("/get_livedata_info", () => Results.Text("""{"wh25":[{"intemp":"23.4","unit":"C","inhumi":"51%"}],"ch_aisle":[{"channel":"1","name":"Nursery","temp":"70.7","unit":"F","humidity":"48%"}]}""", "application/json"));
        await server.StartAsync(Ct);
        return (server, server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    private static async Task<long> CountAsync(FeedingApp app, string first = "")
    {
        await using var data = NpgsqlDataSource.Create(app.Tables);
        await using var command = data.CreateCommand(first + "SELECT count(*) FROM \"EnvironmentReadings\"");
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task UntilAsync(Func<Task<bool>> met)
    {
        for (var i = 0; i < 100; i++, await Task.Delay(50, Ct)) if (await met()) return;
        Assert.Fail("It didn't happen in time.");
    }

    [Fact]
    public async Task The_rooms_are_read_once_a_round_however_many_servers_there_are()
    {
        var (server, address) = await SensorAsync();
        await using var _ = server;
        string[] settings = ["--Ecowitt:Enabled=true", "--Ecowitt:NurseryChannel=1", "--Ecowitt:PollMinutes=5", "--Ecowitt:BaseUrl=" + address];
        await using var app = await FeedingApp.StartAsync(containers, null, settings);
        await using var other = await FeedingApp.StartAsync(containers, app.Database, settings);
        await UntilAsync(async () => await CountAsync(app) == 2);
        using var api = await app.ApiAsync();
        var room = await api.GetAsync<GetRoomResponse>("room");
        Assert.Equal((RoomState.Ready, "Nursery", 21.5, 48), (room.State, room.Sensor, room.TemperatureC, room.HumidityPercent));
        await Task.WhenAll(app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct), other.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct));
        Assert.Equal(2, await CountAsync(app));
        // The next round, and both servers at once.
        await CountAsync(app, "UPDATE \"EnvironmentReadings\" SET \"RecordedAt\" = \"RecordedAt\" - interval '5 minutes'; ");
        await Task.WhenAll(app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct), other.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct));
        Assert.Equal(4, await CountAsync(app));
    }

    [Fact]
    public async Task Turned_off_the_rooms_arent_read_and_what_was_is_back_when_its_on()
    {
        var (server, address) = await SensorAsync();
        await using var _ = server;
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:Enabled=true", "--Ecowitt:NurseryChannel=1", "--Ecowitt:PollMinutes=5", "--Ecowitt:BaseUrl=" + address);
        await UntilAsync(async () => await CountAsync(app) == 2);
        await app.TurnAsync(Switches.Room, false);
        await CountAsync(app, "UPDATE \"EnvironmentReadings\" SET \"RecordedAt\" = \"RecordedAt\" - interval '5 minutes'; ");
        await app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct);
        Assert.Equal(2, await CountAsync(app));
        var browser = await app.SignInAsync("sam");
        Assert.DoesNotContain("21.5", await browser.PageAsync("/feeding/today"), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Room, true);
        using var api = await app.ApiAsync();
        Assert.Equal(21.5, (await api.GetAsync<GetRoomResponse>("room")).TemperatureC);
        await app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct);
        Assert.Equal(4, await CountAsync(app));
    }

    [Fact]
    public async Task With_no_sensor_answering_everything_else_works()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:Enabled=true", "--Ecowitt:NurseryChannel=1", "--Ecowitt:BaseUrl=http://127.0.0.1:9");
        await app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct);
        using var api = await app.ApiAsync();
        Assert.Equal(RoomState.NoReading, (await api.GetAsync<GetRoomResponse>("room")).State);
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(5), Ebm = true, EbmMl = 90 });
    }

    /// <summary>One bad line in feeding.env mustn't stop the house's other parts.</summary>
    [Fact]
    public async Task A_setting_that_cant_be_read_stops_the_room_and_nothing_else()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:Enabled=true", "--Ecowitt:BaseUrl=http://127.0.0.1:9", "--Ecowitt:PollMinutes=five");
        await Task.Delay(500, Ct);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(5), Ebm = true, EbmMl = 90 });
        using var nobody = new HttpClient { BaseAddress = app.Address };
        Assert.True((await nobody.GetAsync("/health/ready", Ct)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task With_no_address_for_the_sensors_none_are_read_and_everything_else_works()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:Enabled=true", "--Ecowitt:NurseryChannel=1");
        // It goes on looking, as an address may be given on a page at any time.
        Assert.False(app.Services.GetRequiredService<RoomReadings>().ExecuteTask!.IsCompleted);
        await app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct);
        using var api = await app.ApiAsync();
        Assert.Equal(RoomState.NoReading, (await api.GetAsync<GetRoomResponse>("room")).State);
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(5), Ebm = true, EbmMl = 90 });
    }

    [Fact]
    public async Task Turned_off_it_takes_none()
    {
        var (server, address) = await SensorAsync();
        await using var _ = server;
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:Enabled=true", "--Ecowitt:NurseryChannel=1", "--Ecowitt:PollMinutes=5", "--Ecowitt:BaseUrl=" + address);
        await UntilAsync(async () => await CountAsync(app) == 2);
        await CountAsync(app, "UPDATE \"EnvironmentReadings\" SET \"RecordedAt\" = \"RecordedAt\" - interval '5 minutes'; ");
        await using (var data = NpgsqlDataSource.Create(app.Database))
        await using (var off = data.CreateCommand("UPDATE home.parts SET is_on = false WHERE id = 'feeding'")) Assert.Equal(1, await off.ExecuteNonQueryAsync(Ct));
        await Task.Delay(1500, Ct); // Foyer keeps the answer for a second.
        await app.Services.GetRequiredService<RoomReadings>().TakeAsync(Ct);
        Assert.Equal(2, await CountAsync(app));
    }
}
