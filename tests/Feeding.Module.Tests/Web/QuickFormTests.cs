using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>What the forms do so there's less to type and to work out.</summary>
public class QuickFormTests(Containers containers)
{
    [Fact]
    public async Task A_weight_in_clothes_is_kept_without_them()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("weight_kg", "5.2"), ("clothing_grams", "150"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var made = Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
        Assert.Equal((5.05, 150d), (made.WeightKg, made.ClothingGrams));
        // The form says what it was last time, and when.
        Assert.Matches("Last 5.05 kg, \\d\\d:\\d\\d", Browsing.Words(await browser.PageAsync("/feeding/log/measurement")));

        // Clothes with nothing weighed are neither here nor there on the form, and a mistake in the API.
        using var length = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("length_cm", "61"), ("clothing_grams", "150"));
        Assert.Equal(HttpStatusCode.Redirect, length.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, "measurements", new Measurement { LengthCm = 61, ClothingGrams = 150 }));
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, "measurements", new Measurement { WeightKg = 5, ClothingGrams = -1 }));
    }

    [Fact]
    public async Task A_temperature_says_where_it_was_taken_and_can_be_put_right()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("temperature_c", "37.2"), ("temperature_site", "3"));
        var made = Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
        Assert.Equal(TemperatureSite.Ear, made.TemperatureSite);
        var page = await browser.PageAsync($"/feeding/timeline/measurement/{made.Id}");
        using var changed = await browser.SubmitAsync(page, "log-measurement", ("temperature_site", "4"));
        Assert.Equal(TemperatureSite.Forehead, (await api.GetAsync<Measurement>($"measurements/{made.Id}")).TemperatureSite);
        // Whoever doesn't say leaves it be, and a new one is under the arm, as before.
        var now = await api.GetAsync<Measurement>($"measurements/{made.Id}");
        (now.TemperatureSite, now.TemperatureC) = (TemperatureSite.Unspecified, 37.4);
        Assert.Equal(TemperatureSite.Forehead, (await api.PutAsync<Measurement>($"measurements/{made.Id}", now)).TemperatureSite);
        Assert.Equal(TemperatureSite.UnderArm, (await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 36.6 })).TemperatureSite);
    }

    [Fact]
    public async Task A_way_of_taking_it_unknown_here_doesnt_hide_the_reading()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var made = await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 36.6 });
        await using (var tables = new Npgsql.NpgsqlConnection(app.Tables))
        {
            await tables.OpenAsync(TestContext.Current.CancellationToken);
            await using var change = new Npgsql.NpgsqlCommand($"UPDATE \"Measurements\" SET \"TemperatureMeasurement_Method\" = '99' WHERE \"Id\" = {made.Id}", tables);
            Assert.Equal(1, await change.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        }

        var read = Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
        Assert.Equal((36.6, TemperatureSite.Unspecified), (read.TemperatureC, read.TemperatureSite));
        // The form opens too, and saving leaves the way it was taken alone.
        var browser = await app.SignInAsync("sam");
        using var saved = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/measurement/{made.Id}"), "log-measurement", ("temperature_c", "36.8"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var now = await api.GetAsync<Measurement>($"measurements/{made.Id}");
        Assert.Equal((36.8, TemperatureSite.Unspecified), (now.TemperatureC, now.TemperatureSite));
    }

    [Fact]
    public async Task A_breastfeed_under_way_is_ended_with_one_press()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(12.2 / 60) });
        var at = $"/feeding/timeline/feed/{feed.Id}";
        Assert.Matches($"href=\"{at}\\?back=today\"[^>]*>[^<]*(<[^>]*>[^<]*)*?Still feeding", await browser.PageAsync("/feeding/today"));
        var page = await browser.PageAsync(at);
        Assert.Contains("End feed", Browsing.Words(page));
        using var ended = await browser.SubmitAsync(page, "log-feed", ("ended", "true"));
        Assert.Equal(12, (await api.GetAsync<Feed>($"feeds/{feed.Id}")).BreastMinutes);
        Assert.DoesNotContain("Still feeding", await browser.PageAsync("/feeding/today"));
        Assert.DoesNotContain("End feed", await browser.PageAsync(at));

        // One nobody timed isn't still going hours later.
        var old = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(4) });
        Assert.DoesNotContain("End feed", await browser.PageAsync($"/feeding/timeline/feed/{old.Id}"));
    }
}
