using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

public class LookingBackTests(Containers containers)
{
    // Always the same offset, so "days ago" is a whole number of days.
    private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static DateTime Today => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Home).Date;

    /// <summary>A time of day at home, that many days ago.</summary>
    private static Google.Protobuf.WellKnownTypes.Timestamp On(int daysAgo, double hour) =>
        Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(TimeZoneInfo.ConvertTimeToUtc(Today.AddDays(-daysAgo).AddHours(hour), Home));

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Brisbane");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    [Fact]
    public async Task Vitamin_d_counts_days_however_it_was_given()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var drops = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "vitamin D", IntervalHours = 20, Active = true });
        var other = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        // Yesterday both ways; the day before with a feed just after midnight; four days ago as a dose just before it. Not today.
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = On(1, 9) });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = On(1, 10) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = On(2, 0.05) });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = other.Id, Time = On(3, 12) });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = On(4, 23.95) });
        var answer = await api.GetAsync<GetVitaminDResponse>("vitamin-d?time_zone=Australia/Brisbane");
        Assert.Equal(30, answer.Days.Count);
        Assert.Equal([4, 2, 1], answer.Days.Where(d => d.Given).Select(d => (Today - DateTime.Parse(d.Date, System.Globalization.CultureInfo.InvariantCulture)).Days));
        // Today isn't over, so not having given it yet doesn't end the run.
        Assert.Equal((3, 2), (answer.DaysGiven, answer.DaysInARow));
        var words = Browsing.Words(await browser.PageAsync("/feeding/vitamin-d"));
        Assert.Contains("3 of 30 days", words);
        Assert.Contains("2 days in a row", words);
        Assert.Contains("Not given yet today", words);

        // A dose of it is vitamin D on Today as well.
        Assert.False((await api.GetAsync<GetTodayResponse>("today?time_zone=Australia/Brisbane")).VitaminD);
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id });
        Assert.True((await api.GetAsync<GetTodayResponse>("today?time_zone=Australia/Brisbane")).VitaminD);
    }

    [Fact]
    public async Task Sleep_by_day_with_the_average_of_the_days_recorded()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = On(1, 9), EndTime = On(1, 10.5) });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = On(1, 13), EndTime = On(1, 14) });
        // By the day it ended.
        var night = await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = On(3, 20), EndTime = On(2, 5) });
        // Too long ago for the average, not for the page.
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = On(20, 9), EndTime = On(20, 10) });
        var html = await browser.PageAsync("/feeding/sleep");
        var words = Browsing.Words(html);
        Assert.Contains("2 sleeps, 2h 30m", words);
        Assert.Contains("1 sleep, 9h", words);
        // 2h 30m and 9h, over the two days that have any.
        Assert.Contains("5h 45m a day", words);
        Assert.Contains($"href=\"/feeding/timeline/sleep/{night.Id}", html);
        Assert.Contains("20:00 to 05:00", words);
    }

    [Fact]
    public async Task A_sleeps_length_is_from_its_times_and_one_over_a_day_isnt_counted()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await using (var db = await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<Feeding.Data.FeedingContext>>(app.Services).CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            // The lengths kept beside them are wrong, as some of the old ones are.
            foreach (var day in new[] { 0, 1 }) db.Add(new Feeding.Models.SleepSession { StartTime = On(day + 1, 22).ToDateTime(), EndTime = On(day, 0).ToDateTime(), DurationMinutes = 600 });
            db.Add(new Feeding.Models.SleepSession { StartTime = On(3, 20).ToDateTime(), EndTime = On(1, 2).ToDateTime(), DurationMinutes = 1800 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var words = Browsing.Words(await browser.PageAsync("/feeding/sleep"));
        Assert.Contains("Today 2h In all", words);
        Assert.Contains("2h a day", words);
        Assert.Contains("1 sleep, 2h", words);
        Assert.Contains("Not counted", words);
        Assert.Contains("1 sleep is down as longer than a day", words);
        Assert.DoesNotContain("10h", words);
        Assert.Contains("1 sleep today, 2h", Browsing.Words(await browser.PageAsync("/feeding/more")));
    }

    [Fact]
    public async Task Observations_by_kind()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = On(40, 9) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.8, LengthCm = 67, Time = On(50, 9) });
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 38.6, Notes = "After a nap", Time = On(41, 9) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Notes = "Very sleepy", Time = On(42, 9) });
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 111, Time = On(43, 9) });
        async Task ShowsAsync(string kind, params string[] shown)
        {
            var words = Browsing.Words(await browser.PageAsync("/feeding/observations" + kind));
            foreach (var said in (string[])["Panadol", "7.8 kg", "38.6 °C", "Very sleepy", "111 mL"]) Assert.Equal(shown.Contains(said), words.Contains(said, StringComparison.Ordinal));
        }

        await ShowsAsync("", "Panadol", "7.8 kg", "38.6 °C", "Very sleepy");
        await ShowsAsync("?kind=elephant", "Panadol", "7.8 kg", "38.6 °C", "Very sleepy");
        await ShowsAsync("?kind=temperature", "38.6 °C");
        await ShowsAsync("?kind=weight", "7.8 kg");
        await ShowsAsync("?kind=length", "7.8 kg");
        await ShowsAsync("?kind=medicine", "Panadol");
        await ShowsAsync("?kind=notes", "38.6 °C", "Very sleepy");
    }
}
