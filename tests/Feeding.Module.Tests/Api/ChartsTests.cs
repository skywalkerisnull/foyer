using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Environment;
using Feeding.Models.Solids;
using Feeding.Services.Ui;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

public class ChartsTests(Containers containers)
{
    private const string Sydney = "&time_zone=Australia%2FSydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ListDaysResponse> DaysAsync(HttpClient api, string first, string last) => api.GetAsync<ListDaysResponse>($"charts/days?first={first}&last={last}{Sydney}");

    [Fact]
    public async Task Feeds_and_nappies_by_the_familys_day()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // 10 July in Sydney is from 14:00 the day before.
        foreach (var feed in (Feed[])
        [
            new() { Formula = true, FormulaMl = 90, Time = Rest.At("2026-07-09T13:59Z") },
            new() { Formula = true, FormulaMl = 100, Ebm = true, EbmMl = 20, Time = Rest.At("2026-07-09T14:01Z") },
            new() { Breast = true, BreastMinutes = 15, Time = Rest.At("2026-07-09T17:01Z") },
            new() { Breast = true, Time = Rest.At("2026-07-09T19:01Z") },
            new() { Formula = true, Time = Rest.At("2026-07-09T23:01Z") },
        ]) await api.PostAsync<Feed>("feeds", feed);
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Dirty = NappySize.Large, Time = Rest.At("2026-07-10T01:00Z") });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Time = Rest.At("2026-07-10T02:00Z") });

        var days = (await DaysAsync(api, "2026-07-09", "2026-07-12")).Days;
        // A day with nothing isn't a day of nought.
        Assert.Equal(["2026-07-09", "2026-07-10"], days.Select(d => d.Date));
        // The gaps are 0:02, 3:00, 2:00 and 4:00: the middle is between 2:00 and 3:00.
        Assert.Equal(new ChartDay
        {
            Date = "2026-07-10", Feeds = 4, BreastFeeds = 2, EbmFeeds = 1, FormulaFeeds = 2, EbmMl = 20, FormulaMl = 100, UnmeasuredFeeds = 1,
            BreastMinutes = 15, TimedBreastFeeds = 1, ShortestBreastMinutes = 15, LongestBreastMinutes = 15, UsualGapMinutes = 150, Wet = 2, Dirty = 1,
        }, days[1]);
        // The one before the first day isn't known.
        Assert.False(days[0].HasUsualGapMinutes);
        Assert.Equal(2, Assert.Single((await DaysAsync(api, "2026-07-10", "2026-07-10")).Days).Wet);
    }

    [Fact]
    public async Task Sleep_by_the_day_it_ended_night_and_day_apart()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // 20:00 to 06:00 over the night the clocks went forward is nine hours. Then a nap from 13:00 to 14:30.
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-10-03T10:00Z"), EndTime = Rest.At("2026-10-03T19:00Z") });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-10-04T02:00Z"), EndTime = Rest.At("2026-10-04T03:30Z") });
        var answer = await DaysAsync(api, "2026-10-01", "2026-10-05");
        var day = Assert.Single(answer.Days);
        Assert.Equal(("2026-10-04", 2, 540, 90, 540), (day.Date, day.Sleeps, day.NightMinutes, day.DayMinutes, day.LongestSleepMinutes));
        Assert.Equal(24, answer.AsleepByHour.Count);
        // 02:00 to 03:00 didn't happen that night.
        Assert.Equal((1, 1, 0, 1, 0, 1, 0.5, 0), (answer.AsleepByHour[20], answer.AsleepByHour[1], answer.AsleepByHour[2], answer.AsleepByHour[5], answer.AsleepByHour[6], answer.AsleepByHour[13], answer.AsleepByHour[14], answer.AsleepByHour[15]));
        Assert.Empty((await DaysAsync(api, "2026-10-03", "2026-10-03")).AsleepByHour);
    }

    [Fact]
    public async Task A_sleep_under_way_counts_up_to_now_and_one_never_ended_doesnt()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            db.SleepSessions.AddRange(new SleepSession { StartTime = DateTime.UtcNow.AddDays(-3) }, new SleepSession { StartTime = DateTime.UtcNow.AddMinutes(-90) });
            await db.SaveChangesAsync(Ct);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Australia/Sydney"));
        var day = Assert.Single((await DaysAsync(api, $"{today.AddDays(-6):yyyy-MM-dd}", $"{today:yyyy-MM-dd}")).Days);
        Assert.Equal(($"{today:yyyy-MM-dd}", 1), (day.Date, day.Sleeps));
        Assert.InRange(day.NightMinutes + day.DayMinutes, 90, 91);
    }

    [Fact]
    public async Task Doses_count_the_period_across_midnight()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var panadol = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        var drops = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Drops", IntervalHours = 1, Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Never given", IntervalHours = 1, Active = true });
        // In Sydney: 13:00, 17:00 and 21:00 on the 9th, then 01:00 and 14:00 on the 10th.
        foreach (var at in (string[])["2026-07-09T03:00Z", "2026-07-09T07:00Z", "2026-07-09T11:00Z", "2026-07-09T15:00Z", "2026-07-10T04:00Z"]) await api.PostAsync<Dose>("doses", new Dose { MedicineId = panadol.Id, Time = Rest.At(at) });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = Rest.At("2026-07-10T04:00Z") });
        var medicines = (await api.GetAsync<ListDoseDaysResponse>($"charts/doses?first=2026-07-10&last=2026-07-10{Sydney}")).Medicines;
        Assert.Equal(["Drops", "Panadol"], medicines.Select(m => m.Name));
        Assert.Equal((false, 24), (medicines[0].HasMaxDoses, medicines[0].PeriodHours));
        // Two that day, but the first was the fourth in a day and a night.
        Assert.Equal(new DoseDay { Date = "2026-07-10", Doses = 2, MostInPeriod = 4 }, Assert.Single(medicines[1].Days));
    }

    [Fact]
    public async Task Growth_beside_the_published_standard_for_a_boy_or_a_girl()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        using var scope = app.Services.CreateScope();
        var profile = scope.ServiceProvider.GetRequiredService<BabyProfileService>();
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 8.95, LengthCm = 74, HeadCm = 44.9, Time = Rest.At("2026-07-01T02:00Z") });
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37, Time = Rest.At("2026-07-01T02:00Z") });
        Task<GetGrowthResponse> GrowthAsync() => api.GetAsync<GetGrowthResponse>("charts/growth?" + Sydney[1..]);

        var growth = await GrowthAsync();
        Assert.Equal((GrowthState.NoBirthDate, 3, 0), (growth.State, growth.Points.Count, growth.Curves.Count));
        Assert.All(growth.Points, p => Assert.False(p.HasAgeMonths || p.HasPercentile));

        await profile.SaveAsync(new() { DateOfBirth = new(2025, 7, 1) });
        growth = await GrowthAsync();
        Assert.Equal((GrowthState.NoSex, 0), (growth.State, growth.Curves.Count));
        Assert.All(growth.Points, p => Assert.Equal((12, false), (Math.Round(p.AgeMonths, 1), p.HasPercentile)));

        // The middle for a girl of a year, and light for a boy.
        await profile.SaveAsync(new() { DateOfBirth = new(2025, 7, 1), Sex = "female" });
        growth = await GrowthAsync();
        Assert.Equal((GrowthState.Ready, 15), (growth.State, growth.Curves.Count));
        Assert.All(growth.Points, p => Assert.InRange(p.Percentile, 48, 52));
        Assert.All(growth.Curves, c => Assert.Equal(c.AgesMonths.Count, c.Figures.Count));
        Assert.Equal(8.9481, growth.Curves.Single(c => c is { Measure: GrowthMeasure.Weight, Percentile: 50 }) is var middle ? middle.Figures[middle.AgesMonths.IndexOf(12)] : 0, 3);
        await profile.SaveAsync(new() { DateOfBirth = new(2025, 7, 1), Sex = "male" });
        Assert.InRange((await GrowthAsync()).Points.Single(p => p.Measure == GrowthMeasure.Weight).Percentile, 23, 26);

        // Past two years there's nothing to compare with, nor before birth.
        await profile.SaveAsync(new() { DateOfBirth = new(2024, 6, 1), Sex = "male" });
        Assert.All((await GrowthAsync()).Points, p => Assert.False(p.HasPercentile));
        await profile.SaveAsync(new() { DateOfBirth = new(2026, 8, 1), Sex = "male" });
        Assert.All((await GrowthAsync()).Points, p => Assert.False(p.HasPercentile));
    }

    [Fact]
    public async Task A_ten_day_olds_percentiles_are_the_published_ones()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BabyProfileService>().SaveAsync(new() { DateOfBirth = new(2026, 6, 21), Sex = "male" });
        foreach (var kg in (double[])[2.667, 3.594, 4.738]) await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = kg, Time = Rest.At("2026-07-01T02:00Z") });
        var points = (await api.GetAsync<GetGrowthResponse>("charts/growth?" + Sydney[1..])).Points;
        Assert.All(points.Zip([2.275, 50, 97.725]), p => Assert.InRange(p.First.Percentile, p.Second - 0.8, p.Second + 0.8));
    }

    [Fact]
    public async Task The_curves_dip_after_birth_as_babies_do()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BabyProfileService>().SaveAsync(new() { DateOfBirth = new(2026, 1, 1), Sex = "male" });
        var middle = (await api.GetAsync<GetGrowthResponse>("charts/growth?" + Sydney[1..])).Curves.Single(c => c is { Measure: GrowthMeasure.Weight, Percentile: 50 });
        Assert.Equal(middle.AgesMonths.Count, middle.Figures.Count);
        Assert.Equal((0, 24), (middle.AgesMonths[0], middle.AgesMonths[^1]));
        Assert.True(middle.Figures[1] < middle.Figures[0]);
        Assert.Equal(3.4879, middle.Figures[middle.AgesMonths.ToList().FindIndex(a => Math.Abs(a * 30.4375 - 7) < 0.01)], 3);
    }

    [Fact]
    public async Task Whats_deleted_isnt_counted_and_an_amount_that_cant_be_read_is_told_apart()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var gone = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Only a deleted dose", IntervalHours = 4, Active = true });
        var stopped = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Deleted since", IntervalHours = 4, Active = true });
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            var at = Rest.At("2026-07-10T01:00Z").ToDateTime();
            foreach (var (amount, deleted) in new[] { ("60 mL", false), ("62.5", false), ("about 60", false), ("500", true) }) db.Add(new FeedingEntry { DateTime = at, IsIF = true, AmountFormula = amount, IsDeleted = deleted });
            db.Add(new FeedingEntry { DateTime = at, IsIF = true });
            db.Add(new FeedingEntry { DateTime = at, WetNappies = NappiesType.S, IsDeleted = true });
            db.Add(new SleepSession { StartTime = at, EndTime = at.AddHours(1), IsDeleted = true });
            db.Add(new Feeding.Models.Medications.MedicationDose { MedicineId = gone.Id, AdministeredAt = at, IsDeleted = true });
            db.Add(new Feeding.Models.Medications.MedicationDose { MedicineId = stopped.Id, AdministeredAt = at });
            (await db.Medicines.SingleAsync(m => m.Id == stopped.Id, Ct)).IsDeleted = true;
            await db.SaveChangesAsync(Ct);
        }

        var day = Assert.Single((await DaysAsync(api, "2026-07-10", "2026-07-10")).Days);
        Assert.Equal((4, 0, 0), (day.Feeds, day.Wet, day.Sleeps));
        Assert.Equal((1, 3), (day.UnmeasuredFeeds, day.UnreadableFeeds));
        Assert.Equal(["Deleted since"], (await api.GetAsync<ListDoseDaysResponse>($"charts/doses?first=2026-07-10&last=2026-07-10{Sydney}")).Medicines.Select(m => m.Name));
    }

    [Fact]
    public async Task By_the_hour_leaves_out_today_and_a_sleep_is_no_longer_than_its_times()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var today = DateTime.UtcNow.Date;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            // An hour a day for three days, one of them with a length that isn't so, and a minute today.
            for (var n = 1; n <= 3; n++) db.Add(new SleepSession { StartTime = today.AddDays(-n).AddHours(3), EndTime = today.AddDays(-n).AddHours(4), DurationMinutes = n == 1 ? 600 : 60 });
            db.Add(new SleepSession { StartTime = today.AddMilliseconds(-2), EndTime = today.AddMilliseconds(1), DurationMinutes = 0 });
            // Never ended until days later.
            db.Add(new SleepSession { StartTime = today.AddDays(-20), EndTime = today.AddDays(-17).AddHours(-12) });
            await db.SaveChangesAsync(Ct);
        }

        Task<ListDaysResponse> Utc(int first) => api.GetAsync<ListDaysResponse>($"charts/days?first={today.AddDays(first):yyyy-MM-dd}&last={today:yyyy-MM-dd}&time_zone=UTC");
        var answer = await Utc(-3);
        Assert.Equal(1, answer.AsleepByHour[3]);
        Assert.Equal([60, 60, 60], answer.Days.Take(3).Select(d => d.LongestSleepMinutes));
        // More than a day long can't be right: it's counted, and not charted.
        var odd = (await Utc(-25)).Days[0];
        Assert.Equal((0, 0, 1), (odd.Sleeps, odd.LongestSleepMinutes, odd.OverlongSleeps));
    }

    [Fact]
    public async Task Solids_by_week_and_the_nurserys_temperature()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Ecowitt:NurseryChannel=1");
        using var api = await app.ApiAsync();
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            var allergen = await db.FoodClassifications.FirstOrDefaultAsync(c => c.Name == "Allergen", Ct) ?? new FoodClassification { Name = "Allergen" };
            var egg = new SolidFood { Name = "Test egg", Classifications = { allergen } };
            var pear = new SolidFood { Name = "Test pear" };
            // Sunday the 5th, then Monday the 6th.
            db.AddRange(new SolidFoodLog { Food = pear, LogDate = new(2026, 7, 5) }, new SolidFoodLog { Food = pear, LogDate = new(2026, 7, 6) }, new SolidFoodLog { Food = egg, LogDate = new(2026, 7, 7) },
                new SolidFoodLog { Food = egg, LogDate = new(2026, 7, 12) }, new FoodReaction { ReactionDate = new(2026, 7, 7), Description = "Rash" });
            foreach (var (at, channel, c) in new[] { ("2026-07-10T00:01Z", 1, 20.0m), ("2026-07-10T00:14Z", 1, 21.0m), ("2026-07-10T00:16Z", 1, 22.0m), ("2026-07-10T00:16Z", 2, 5.0m) })
                db.Add(new EnvironmentReading { RecordedAt = Rest.At(at).ToDateTime(), Channel = channel, SensorName = channel == 1 ? "Nursery" : "Shed", TemperatureCelsius = c });
            await db.SaveChangesAsync(Ct);
        }

        var weeks = (await api.GetAsync<ListSolidsWeeksResponse>("charts/solids?first=2026-07-05&last=2026-07-08")).Weeks;
        Assert.Equal([new SolidsWeek { Date = "2026-06-29", Foods = 1 }, new SolidsWeek { Date = "2026-07-06", Foods = 2, Allergens = 1, Reactions = 1 }], weeks);

        var room = await api.GetAsync<ListRoomTemperaturesResponse>($"charts/room?first=2026-07-10&last=2026-07-10{Sydney}");
        Assert.Equal(("Nursery", 5), (room.Sensor, room.MinutesEach));
        Assert.Equal([(Rest.At("2026-07-10T00:00Z"), 20), (Rest.At("2026-07-10T00:10Z"), 21), (Rest.At("2026-07-10T00:15Z"), 22)], room.Temperatures.Select(t => (t.Time, t.TemperatureC)));
        // As finely as today's app draws it: the first day, how long each part is, and how many there are.
        foreach (var (first, each, parts) in new[] { ("2026-07-09", 5, 3), ("2026-07-08", 15, 2), ("2026-07-04", 15, 2), ("2026-07-03", 60, 1), ("2026-06-11", 60, 1), ("2026-06-10", 180, 1) })
        {
            room = await api.GetAsync<ListRoomTemperaturesResponse>($"charts/room?first={first}&last=2026-07-10{Sydney}");
            Assert.Equal((first, each, parts), (first, room.MinutesEach, room.Temperatures.Count));
            if (each != 15) continue;
            Assert.Equal([(Rest.At("2026-07-10T00:00Z"), 20.5), (Rest.At("2026-07-10T00:15Z"), 22)], room.Temperatures.Select(t => (t.Time, t.TemperatureC)));
            Assert.Equal([2, 1], room.Temperatures.Select(t => t.Readings));
            // What was read, which the average hides.
            Assert.Equal([(20, 21), (22, 22)], room.Temperatures.Select(t => (t.LowestC, t.HighestC)));
        }
    }

    [Theory]
    [InlineData("charts/days?first=2026-07-01&last=2026-07-02", "time_zone")]
    [InlineData("charts/days?first=01/07/2026&last=2026-07-02&time_zone=Australia/Sydney", "first")]
    [InlineData("charts/doses?first=2026-07-03&last=2026-07-02&time_zone=Australia/Sydney", "last")]
    [InlineData("charts/room?first=2025-07-01&last=2026-07-02&time_zone=Australia/Sydney", "last")]
    [InlineData("charts/solids?first=2026-07-01", "last")]
    public async Task What_it_cant_answer_is_said(string path, string field)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal([field], (await api.RefusedAsync(HttpMethod.Get, path)).Keys);
    }
}
