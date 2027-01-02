using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Potager.Api;

namespace Potager.IntegrationTests;

/// <summary>The garden's settings where a page or the database is what follows them. The sums are in the unit tests.</summary>
public sealed class GardenSettingsTests(Services services)
{
    private const string Beds = "/potager/v1/beds";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task SetAsync(HttpClient api, params (string Id, string Value)[] settings)
    {
        foreach (var (id, value) in settings)
        {
            using var answer = await api.PutAsJsonAsync("/v1/settings/potager." + id, new { value }, Ct);
            Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }

        await Arrangement.SettleAsync();
    }

    [Fact, Setting("potager.map_steps"), Setting("potager.map_turn"), Setting("potager.copy_gap"), Setting("potager.map_undo"), Setting("potager.map_undo_for")]
    public async Task The_map_goes_by_the_homes_own_steps_gap_and_undoing()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        await api.ReadAsync("/v1/assistants");
        var area = await api.AreaAsync("Back");
        // Any whole degree is taken, whatever the steps are.
        var bed = (string)(await api.AddAsync(Beds, new { name = "Box 1", widthCm = 60, lengthCm = 60, placement = new { areaId = area, xCm = 100, yCm = 100, turnDeg = 20 } }))["id"]!;
        using var alex = await foyer.SignInAsync("alex");
        var page = await alex.GetStringAsync("/potager/garden/edit?bed=" + bed, Ct);
        Assert.Contains("data-step=\"5\" data-turn=\"15\"", page, StringComparison.Ordinal);
        await SetAsync(api, ("map_steps", "20"), ("map_turn", "45"), ("copy_gap", "40"), ("map_undo", "5"));
        page = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/garden/edit?bed=" + bed, Ct));
        foreach (var has in new[] { "data-step=\"20\" data-turn=\"45\"", "Turn 45° clockwise", "Left 20 cm" }) Assert.Contains(has, page, StringComparison.Ordinal);

        // Six more, 40 cm apart along its own row. All of them can be undone, though the home remembers five.
        var more = (await api.AddAsync($"{Beds}/{bed}:copy", new { count = 6 })).All("beds");
        Assert.Equal((194, 134), ((int)more[0]!["placement"]!["xCm"]!, (int)more[0]!["placement"]!["yCm"]!));
        async Task<string?> LastAsync() => (string?)(await api.ReadAsync("/potager/v1/garden"))["lastMove"]?["id"];
        for (var i = 0; i < 6; i++) await api.AddAsync($"/potager/v1/garden/moves/{await LastAsync()}:undo", new { });
        Assert.Single((await api.ReadAsync(Beds)).All("beds"));
        // One at a time, it's the latest five.
        for (var x = 100; x < 107; x++) await api.AddAsync($"{Beds}/{bed}:place", new { placement = new { areaId = area, xCm = x, yCm = 100, turnDeg = 20 } });
        for (var i = 0; i < 5; i++) await api.AddAsync($"/potager/v1/garden/moves/{await LastAsync()}:undo", new { });
        Assert.Null(await LastAsync());

        // Two days ago is gone, until they last longer.
        await api.AddAsync($"{Beds}/{bed}:place", new { placement = new { areaId = area, xCm = 120, yCm = 100, turnDeg = 20 } });
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var command = data.CreateCommand("UPDATE potager.map_moves SET moved_at = moved_at - interval '2 days'")) await command.ExecuteNonQueryAsync(Ct);
        Assert.Null(await LastAsync());
        await SetAsync(api, ("map_undo_for", "3"));
        Assert.NotNull(await LastAsync());
    }

    [Fact, Setting("potager.lists_show"), Setting("potager.lists_past")]
    public async Task Each_person_has_as_many_jobs_and_finished_plantings_as_they_chose()
    {
        await using var foyer = await Garden.StartAsync(services, false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        for (var i = 1; i <= 4; i++)
        {
            var bed = await api.BedAsync(also: new { name = $"Row {i}", waterEveryDays = 1 });
            await api.PlantingAsync("Tomatoes", bed, 5, 60);
            var was = await api.PlantingAsync("Basil", bed, 50, 10);
            await api.AddAsync($"/potager/v1/plantings/{was}:finish", new { finishedOn = Garden.Day(-i), outcome = "OUTCOME_WELL" });
        }

        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        async Task<(int Jobs, int Past)> SeesAsync(HttpClient browser)
        {
            var (home, garden) = (await browser.GetStringAsync("/", Ct), await browser.GetStringAsync("/potager/garden", Ct));
            return (home.Split("<strong>Water Row").Length - 1, garden[Math.Max(0, garden.IndexOf("Finished", StringComparison.Ordinal))..].Split("Basil").Length - 1);
        }

        Assert.Equal((3, 4), await SeesAsync(alex));
        await SetAsync(api, ("lists_show", "4"), ("lists_past", "2"));
        Assert.Equal((4, 2), await SeesAsync(alex));
        Assert.Equal((4, 2), await SeesAsync(sam));
    }

    [Fact, Setting("potager.use_this_season"), Setting("potager.to_pantry_within"), Setting("potager.forecast_days")]
    public async Task Seed_the_pantry_and_the_forecast_go_by_their_settings()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        await api.AddAsync("/potager/v1/seed-packets:add", new { packets = new[] { new { plantId = await api.PlantAsync("Basil"), useBy = Garden.Day(240) } } });
        async Task<string> AgeAsync() => (string)(await api.ReadAsync("/potager/v1/seed-packets")).All("packets").Single()!["age"]!;
        Assert.Equal("SEED_AGE_USE_THIS_SEASON", await AgeAsync());
        var planting = await api.PlantingAsync("Tomatoes", await api.BedAsync(), 60, 0);
        await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantingId = planting, amount = 500, unit = "HARVEST_UNIT_GRAM", pickedOn = Garden.Day(-20) } });
        async Task<bool> OffersAsync() => (bool?)(await api.ReadAsync("/potager/v1/harvests")).All("harvests").Single()!["forPantry"] ?? false;
        Assert.False(await OffersAsync());
        await SetAsync(api, ("use_this_season", "6"), ("to_pantry_within", "30"));
        Assert.Equal("SEED_AGE_GOOD", await AgeAsync());
        Assert.True(await OffersAsync());
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("For something picked in the last 30 days.", await alex.GetStringAsync("/potager/harvests/new", Ct), StringComparison.Ordinal);

        foreach (var (settings, days) in new[] { ((ISettings)new Chosen(16), 16), (new Chosen(7), 7) })
        {
            using var home = foyer.InItsHome();
            await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
            var asked = new Asked();
            await ActivatorUtilities.CreateInstance<Boxes>(scope.ServiceProvider, asked, settings).NowAsync(Ct);
            Assert.Equal(Garden.Today.AddDays(days), asked.To);
        }
    }

    private sealed class Chosen(int days) : ISettings
    {
        public T Get<T>(Setting<T> setting, Whom whom = default) => setting.Id == Rules.GardenSettings.ForecastDays.Id && whom.IsPlatform ? (T)(object)days : setting.Of(setting.Usual);
    }

    private sealed class Asked : IWeather
    {
        public DateOnly To { get; private set; }
        public Task<HomeWeather?> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            To = to;
            return Task.FromResult<HomeWeather?>(null);
        }
    }
}
