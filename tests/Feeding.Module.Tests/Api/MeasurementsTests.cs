using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Measurements;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

public class MeasurementsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recorded_once_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Measurement { Time = Rest.Ago(2), WeightKg = 7.845, LengthCm = 67.5, HeadCm = 43.2, Notes = "At the clinic", ClientId = Rest.NewId() };
        var made = await api.PostAsync<Measurement>("measurements", sent);
        Assert.Equal((7.845, 67.5, 43.2), (made.WeightKg, made.LengthCm, made.HeadCm));
        Assert.Equal(made.Id, (await api.PostAsync<Measurement>("measurements", sent)).Id);
        Assert.Equal(made, Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements));
        var stale = made.Clone();
        made.WeightKg = 7.9;
        Assert.Equal(7.9, (await api.PutAsync<Measurement>($"measurements/{made.Id}", made)).WeightKg);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"measurements/{made.Id}", stale));
        await api.SendAsync<DeleteMeasurementResponse>(HttpMethod.Delete, $"measurements/{made.Id}");
        Assert.Empty((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
        Assert.Equal(7.9, (await api.PostAsync<Measurement>($"measurements/{made.Id}:restore")).WeightKg);
    }

    [Fact]
    public async Task Each_is_kept_as_todays_app_keeps_it()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var weight = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.8 });
        var length = await api.PostAsync<Measurement>("measurements", new Measurement { LengthCm = 67 });
        var head = await api.PostAsync<Measurement>("measurements", new Measurement { HeadCm = 43 });
        var hot = await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 38.6 });
        var both = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.8, LengthCm = 67 });
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        var rows = await db.Measurements.ToDictionaryAsync(m => m.Id, Ct);
        Assert.Equal(7800m, Assert.IsType<WeightMeasurement>(rows[weight.Id]).WeightGrams);
        Assert.Equal(67m, Assert.IsType<HeightMeasurement>(rows[length.Id]).HeightCentimetres);
        Assert.Equal(43m, Assert.IsType<HeadCircumferenceMeasurement>(rows[head.Id]).HeadCircumferenceCm);
        Assert.Equal(38.6m, Assert.IsType<TemperatureMeasurement>(rows[hot.Id]).TemperatureCelsius);
        Assert.Equal((7800m, 67m, null), Assert.IsType<GrowthMeasurement>(rows[both.Id]) is var g ? (g.WeightGrams, g.HeightCentimetres, g.HeadCircumferenceCm) : default);
    }

    [Fact]
    public async Task Changing_one_keeps_what_isnt_sent_here()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        // The baby weighs 7.6 kg: 7.8 in 200 g of clothes.
        var row = new WeightMeasurement { DateTime = DateTime.UtcNow.AddHours(-3), WeightGrams = 7800, IsClothed = true, ClothingWeightGrams = 200, ScaleType = WeightScaleType.HospitalGrade };
        db.Add(row);
        db.Add(new SleepMeasurement { DateTime = DateTime.UtcNow, DurationMinutes = 50 });
        await db.SaveChangesAsync(Ct);
        var read = Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements);
        Assert.Equal((7.6, 200), (read.WeightKg, read.ClothingGrams));
        (read.Time, read.WeightKg) = (Rest.Ago(1), 7.65);
        Assert.Equal(7.65, (await api.PutAsync<Measurement>($"measurements/{read.Id}", read)).WeightKg);
        db.ChangeTracker.Clear();
        var after = await db.WeightMeasurements.SingleAsync(Ct);
        Assert.Equal((7850m, true, 200m, WeightScaleType.HospitalGrade), (after.WeightGrams, after.IsClothed, after.ClothingWeightGrams, after.ScaleType));
    }

    [Fact]
    public async Task How_it_was_done_is_kept_and_nobody_having_said_is_too()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // Every answer comes back as it was given, today's app's usual ones too, and so does none.
        foreach (var scale in Enum.GetValues<ScaleKind>()) Assert.Equal(scale, (await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7, Scale = scale })).Scale);
        foreach (var method in Enum.GetValues<LengthMethod>()) Assert.Equal(method, (await api.PostAsync<Measurement>("measurements", new Measurement { LengthCm = 67, LengthMethod = method })).LengthMethod);
        foreach (var posture in Enum.GetValues<LengthPosture>()) Assert.Equal(posture, (await api.PostAsync<Measurement>("measurements", new Measurement { LengthCm = 67, LengthPosture = posture })).LengthPosture);
        Assert.False((await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37 })).HasRoomTemperatureC);
        foreach (var room in (double[])[22, 19.5, 0]) Assert.Equal(room, (await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37, RoomTemperatureC = room })).RoomTemperatureC);

        // Both at once, then each changed, and then nobody having said after all.
        var both = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7, LengthCm = 67, Scale = ScaleKind.DigitalBaby, LengthMethod = LengthMethod.Mat, LengthPosture = LengthPosture.Lying });
        Assert.Equal((ScaleKind.DigitalBaby, LengthMethod.Mat, LengthPosture.Lying), (both.Scale, both.LengthMethod, both.LengthPosture));
        (both.Scale, both.LengthMethod, both.LengthPosture) = (ScaleKind.Hospital, LengthMethod.Stadiometer, LengthPosture.Standing);
        both = await api.PutAsync<Measurement>($"measurements/{both.Id}", both);
        Assert.Equal((ScaleKind.Hospital, LengthMethod.Stadiometer, LengthPosture.Standing), (both.Scale, both.LengthMethod, both.LengthPosture));
        (both.Scale, both.LengthMethod, both.LengthPosture) = (0, 0, 0);
        both = await api.PutAsync<Measurement>($"measurements/{both.Id}", both);
        Assert.Equal((ScaleKind.Unspecified, LengthMethod.Unspecified, LengthPosture.Unspecified), (both.Scale, both.LengthMethod, both.LengthPosture));
        var hot = await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37, RoomTemperatureC = 22 });
        hot.ClearRoomTemperatureC();
        hot = await api.PutAsync<Measurement>($"measurements/{hot.Id}", hot);
        Assert.Equal(22, hot.RoomTemperatureC); // Left out is as it was.
        hot.NoRoomTemperature = true;
        Assert.Equal(["no_room_temperature"], (await api.RefusedAsync(HttpMethod.Put, $"measurements/{hot.Id}", hot)).Keys);
        hot.ClearRoomTemperatureC();
        Assert.False((await api.PutAsync<Measurement>($"measurements/{hot.Id}", hot)).HasRoomTemperatureC);

        // Each is only of what it's of.
        async Task Refused(string field, Measurement m) => Assert.Equal([field], (await api.RefusedAsync(HttpMethod.Post, "measurements", m)).Keys);
        await Refused("scale", new() { LengthCm = 67, Scale = ScaleKind.Other });
        await Refused("scale", new() { WeightKg = 7, Scale = (ScaleKind)77 });
        await Refused("length_method", new() { WeightKg = 7, LengthMethod = LengthMethod.Tape });
        await Refused("length_posture", new() { HeadCm = 40, LengthPosture = LengthPosture.Lying });
        await Refused("room_temperature_c", new() { WeightKg = 7, RoomTemperatureC = 20 });
        await Refused("room_temperature_c", new() { TemperatureC = 37, RoomTemperatureC = 72 });
        await Refused("room_temperature_c", new() { TemperatureC = 37, RoomTemperatureC = double.NaN });
    }

    /// <summary>Whoever was written before there were such fields, or has nothing to say of them, takes nothing away.</summary>
    [Fact]
    public async Task What_a_change_leaves_out_stays_as_it_was()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        var at = DateTime.UtcNow.AddHours(-3);
        var (grown, hot) = (new GrowthMeasurement { DateTime = at, WeightGrams = 7700, HeightCentimetres = 67, ScaleType = WeightScaleType.HospitalGrade, HeightMethod = HeightMeasureMethod.MeasuringTape, IsMeasuredLyingDown = false },
            new TemperatureMeasurement { DateTime = at, TemperatureCelsius = 37, RoomTemperature = 25 });
        db.AddRange(grown, hot);
        await db.SaveChangesAsync(Ct);
        var (was, warm) = (await api.GetAsync<Measurement>($"measurements/{grown.Id}"), await api.GetAsync<Measurement>($"measurements/{hot.Id}"));
        await api.PutAsync<Measurement>($"measurements/{was.Id}", new Measurement { Id = was.Id, Time = was.Time, UpdateTime = was.UpdateTime, WeightKg = 7.75, LengthCm = 67 });
        await api.PutAsync<Measurement>($"measurements/{warm.Id}", new Measurement { Id = warm.Id, Time = warm.Time, UpdateTime = warm.UpdateTime, TemperatureC = 37.4 });
        (was, warm) = (await api.GetAsync<Measurement>($"measurements/{was.Id}"), await api.GetAsync<Measurement>($"measurements/{warm.Id}"));
        Assert.Equal((7.75, ScaleKind.Hospital, LengthMethod.Tape, LengthPosture.Standing), (was.WeightKg, was.Scale, was.LengthMethod, was.LengthPosture));
        Assert.Equal((37.4, 25), (warm.TemperatureC, warm.RoomTemperatureC));
    }

    /// <summary>It writes a usual answer whether or not anyone chose it, so that isn't said to have been chosen. Any other had to be.</summary>
    [Fact]
    public async Task What_todays_app_filled_in_isnt_taken_for_an_answer()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        var at = DateTime.UtcNow.AddHours(-3);
        BaseMeasurement[] rows =
        [
            new GrowthMeasurement { DateTime = at, WeightGrams = 7000, HeightCentimetres = 67 }, new TemperatureMeasurement { DateTime = at, TemperatureCelsius = 37, RoomTemperature = 22 },
            new GrowthMeasurement { DateTime = at, WeightGrams = 7000, HeightCentimetres = 67, ScaleType = WeightScaleType.MechanicalBaby, HeightMethod = HeightMeasureMethod.MeasuringTape, IsMeasuredLyingDown = false },
            new TemperatureMeasurement { DateTime = at, TemperatureCelsius = 37, RoomTemperature = 25 },
        ];
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
        var read = new List<Measurement>();
        foreach (var row in rows) read.Add(await api.GetAsync<Measurement>($"measurements/{row.Id}"));
        Assert.Equal((ScaleKind.Unspecified, LengthMethod.Unspecified, LengthPosture.Unspecified, false), (read[0].Scale, read[0].LengthMethod, read[0].LengthPosture, read[1].HasRoomTemperatureC));
        Assert.Equal((ScaleKind.MechanicalBaby, LengthMethod.Tape, LengthPosture.Standing, 25), (read[2].Scale, read[2].LengthMethod, read[2].LengthPosture, read[3].RoomTemperatureC));

        // Putting something else right doesn't touch what it wrote, for whoever reads that.
        foreach (var one in read)
        {
            one.Notes = "At the clinic";
            await api.PutAsync<Measurement>($"measurements/{one.Id}", one);
        }

        db.ChangeTracker.Clear();
        Assert.Equal([22m, 25m], await db.TemperatureMeasurements.OrderBy(t => t.Id).Select(t => t.RoomTemperature!.Value).ToListAsync(Ct));
        Assert.Equal([WeightScaleType.DigitalBaby, WeightScaleType.MechanicalBaby], await db.GrowthMeasurements.OrderBy(g => g.Id).Select(g => g.ScaleType).ToListAsync(Ct));
        // And it still isn't an answer. The same one, said, is.
        var usual = await api.GetAsync<Measurement>($"measurements/{rows[0].Id}");
        Assert.Equal(ScaleKind.Unspecified, usual.Scale);
        usual.Scale = ScaleKind.DigitalBaby;
        Assert.Equal(ScaleKind.DigitalBaby, (await api.PutAsync<Measurement>($"measurements/{usual.Id}", usual)).Scale);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        async Task Refused(string field, Measurement m) => Assert.Contains(field, (await api.RefusedAsync(HttpMethod.Post, "measurements", m)).Keys);
        await Refused("weight_kg", new());
        // Grams where kilograms go.
        await Refused("weight_kg", new() { WeightKg = 7800 });
        await Refused("weight_kg", new() { WeightKg = double.NaN });
        await Refused("length_cm", new() { LengthCm = 0.67 });
        await Refused("head_cm", new() { HeadCm = 120 });
        await Refused("head_cm", new() { WeightKg = 7.8, HeadCm = 43 });
        // Fahrenheit.
        await Refused("temperature_c", new() { TemperatureC = 98.6 });
        await Refused("weight_kg", new() { TemperatureC = 37, WeightKg = 7.8 });
        var weight = await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.8 });
        weight.ClearWeightKg();
        weight.LengthCm = 67;
        Assert.NotEmpty(await api.RefusedAsync(HttpMethod.Put, $"measurements/{weight.Id}", weight));
    }

    [Fact]
    public async Task A_figure_that_isnt_touched_stays_exactly_as_it_is_even_one_that_couldnt_be_typed_now()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var contexts = app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>();
        int id;
        await using (var db = await contexts.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var old = new GrowthMeasurement { DateTime = DateTime.UtcNow.AddDays(-1), WeightGrams = 3456.7m, HeightCentimetres = 0 };
            db.Add(old);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            id = old.Id;
        }

        var read = await api.GetAsync<Measurement>($"measurements/{id}");
        // As a form of three decimals sends it back.
        (read.WeightKg, read.Notes) = (3.457, "Noted");
        await api.PutAsync<Measurement>($"measurements/{id}", read);
        await using (var db = await contexts.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var now = await db.GrowthMeasurements.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal((3456.7m, 0m, "Noted"), (now.WeightGrams, now.HeightCentimetres, now.Notes));
        }
    }
}
