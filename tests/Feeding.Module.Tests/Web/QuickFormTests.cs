using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Measurements;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
    public async Task How_it_was_measured_may_be_said_and_isnt_said_for_anyone()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        async Task<Measurement> LogAsync(params (string, string?)[] typed)
        {
            using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", typed);
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            return (await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements.MaxBy(m => m.Id)!;
        }

        static string Ticked(string page, string name) => System.Text.RegularExpressions.Regex.Match(page, $"name=\"{name}\" value=\"(\\d)\" checked").Groups[1].Value;
        string[] choices = ["scale", "length_method", "length_posture"];
        // "Not said" is what's ticked until someone says.
        var form = await browser.PageAsync("/feeding/log/measurement");
        Assert.All(choices, name => Assert.Equal("0", Ticked(form, name)));
        var plain = await LogAsync(("weight_kg", "5.2"), ("length_cm", "61"));
        Assert.Equal((ScaleKind.Unspecified, LengthMethod.Unspecified, LengthPosture.Unspecified), (plain.Scale, plain.LengthMethod, plain.LengthPosture));
        Assert.False((await LogAsync(("temperature_c", "37.2"))).HasRoomTemperatureC);

        var said = await LogAsync(("weight_kg", "5.2"), ("length_cm", "61"), ("scale", "1"), ("length_method", "4"), ("length_posture", "1"));
        Assert.Equal((ScaleKind.DigitalBaby, LengthMethod.Tape, LengthPosture.Lying), (said.Scale, said.LengthMethod, said.LengthPosture));
        // Said of a length, and only a weight typed: neither here nor there.
        Assert.Equal((3, 0), await LogAsync(("weight_kg", "5.3"), ("scale", "3"), ("length_method", "4")) is var one ? ((int)one.Scale, (int)one.LengthMethod) : default);
        // With the head it's two records, and each has its own.
        await LogAsync(("weight_kg", "5.4"), ("head_cm", "38"), ("scale", "2"));
        Assert.Contains((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements, m => m is { WeightKg: 5.4, Scale: ScaleKind.MechanicalBaby });

        // Put right, and taken back.
        var at = $"/feeding/timeline/measurement/{said.Id}";
        var page = await browser.PageAsync(at);
        Assert.Equal(["1", "4", "1"], choices.Select(name => Ticked(page, name)));
        using (var changed = await browser.SubmitAsync(page, "log-measurement", ("scale", "0"), ("length_posture", "2"))) Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        said = await api.GetAsync<Measurement>($"measurements/{said.Id}");
        Assert.Equal((ScaleKind.Unspecified, LengthMethod.Tape, LengthPosture.Standing), (said.Scale, said.LengthMethod, said.LengthPosture));

        var warm = await LogAsync(("temperature_c", "37.2"), ("room_temperature_c", "21,5"));
        Assert.Equal(21.5, warm.RoomTemperatureC);
        page = await browser.PageAsync($"/feeding/timeline/measurement/{warm.Id}");
        Assert.Contains("name=\"room_temperature_c\"", page);
        Assert.Contains("value=\"21.5\"", page);
        using (var wrong = await browser.SubmitAsync(page, "log-measurement", ("room_temperature_c", "70"))) Assert.Contains("Use 0 to 50 °C.", Browsing.Words(await wrong.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
        using (await browser.SubmitAsync(page, "log-measurement", ("room_temperature_c", ""))) { }
        Assert.False((await api.GetAsync<Measurement>($"measurements/{warm.Id}")).HasRoomTemperatureC);
    }

    /// <summary>One opened before a deploy that added boxes to it.</summary>
    [Fact]
    public async Task A_form_without_the_boxes_takes_no_answer_away()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        var at = DateTime.UtcNow.AddHours(-3);
        var (grown, hot) = (new GrowthMeasurement { DateTime = at, WeightGrams = 7700, HeightCentimetres = 67, ScaleType = WeightScaleType.HospitalGrade, HeightMethod = HeightMeasureMethod.MeasuringTape, IsMeasuredLyingDown = false },
            new TemperatureMeasurement { DateTime = at, TemperatureCelsius = 37, RoomTemperature = 25 });
        db.AddRange(grown, hot);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        async Task<Measurement> ChangeAsync(int id, string box, string figure)
        {
            var form = Browsing.Form(await browser.PageAsync($"/feeding/timeline/measurement/{id}"), "log-measurement");
            var fields = form.Fields.Where(f => f.Key is not ("scale" or "length_method" or "length_posture" or "room_temperature_c")).ToDictionary(f => f.Key, f => f.Key == box ? figure : f.Value);
            Assert.True(form.Fields.Count > fields.Count);
            using var saved = await browser.PostAsync(form.Action, new FormUrlEncodedContent(fields), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            return await api.GetAsync<Measurement>($"measurements/{id}");
        }

        var was = await ChangeAsync(grown.Id, "weight_kg", "7.75");
        Assert.Equal((7.75, ScaleKind.Hospital, LengthMethod.Tape, LengthPosture.Standing), (was.WeightKg, was.Scale, was.LengthMethod, was.LengthPosture));
        var warm = await ChangeAsync(hot.Id, "temperature_c", "37.4");
        Assert.Equal((37.4, 25), (warm.TemperatureC, warm.RoomTemperatureC));
    }

    [Fact]
    public async Task A_rooms_temperature_without_the_babys_isnt_dropped_without_a_word()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        using var refused = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("weight_kg", "5.2"), ("room_temperature_c", "21"));
        var page = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Enter the baby's temperature too, or clear the room's.", Browsing.Words(page));
        Assert.Contains("value=\"21\"", page);
        Assert.Empty((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
    }

    [Fact]
    public async Task Someone_elses_answer_isnt_lost_and_is_shown_when_both_changed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var made = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 5 });
        var open = await browser.PageAsync($"/feeding/timeline/measurement/{made.Id}");
        made.Scale = ScaleKind.Hospital;
        await api.PutAsync<Measurement>($"measurements/{made.Id}", made);
        using var told = await browser.SubmitAsync(open, "log-measurement", ("weight_kg", "5.1"));
        var html = await told.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Scales Hospital", Browsing.Words(html));
        using (await browser.SubmitAsync(html, "log-measurement")) { }
        Assert.Equal((5.1, ScaleKind.Hospital), await api.GetAsync<Measurement>($"measurements/{made.Id}") is var now ? (now.WeightKg, now.Scale) : default);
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

        // One nobody timed isn't still going hours later, though it can be ended there for as long as a feed can last.
        var late = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(4) });
        Assert.DoesNotContain("Still feeding", await browser.PageAsync("/feeding/today"));
        Assert.Contains("End feed", await browser.PageAsync($"/feeding/timeline/feed/{late.Id}"));
        var old = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(11) });
        Assert.DoesNotContain("End feed", await browser.PageAsync($"/feeding/timeline/feed/{old.Id}"));
    }
}
