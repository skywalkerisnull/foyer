using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Feeding.Module.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>What the last comparison with the app before this found missing or different.</summary>
public class AsTodaysAppTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    private static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Sydney);

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync(string zone = "Australia/Sydney")
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=" + zone);
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    [Fact]
    public async Task A_meal_that_was_planned_and_missed_stays_on_home_until_the_day_is_over()
    {
        // Wherever it's between six and seven in the evening just now.
        var zone = TimeZoneInfo.GetSystemTimeZones().First(z => z.Id.Contains('/') && !z.Id.StartsWith("Etc", StringComparison.Ordinal) && TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, z).Hour == 18);
        var (app, browser, api) = await OpenAsync(zone.Id);
        await using var _ = app;
        var pear = await api.FoodAsync("Pear");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{today:yyyy-MM-dd}", MealOfDay = MealOfDay.Breakfast, Items = { new PlannedItem { FoodId = pear.Id } } });
        foreach (var meal in (MealOfDay[])[MealOfDay.Lunch, MealOfDay.Snack, MealOfDay.Dinner])
            await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{today:yyyy-MM-dd}", MealOfDay = meal, Items = { new PlannedItem { FoodId = pear.Id } } });
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{today.AddDays(1):yyyy-MM-dd}", MealOfDay = MealOfDay.Lunch, Items = { new PlannedItem { FoodId = pear.Id } } });
        var words = Browsing.Words(await browser.PageAsync("/feeding/today"));
        Assert.DoesNotContain("Nothing planned", words);
        Assert.Contains("Today, breakfast", words);
        // Nor do those hide what's next.
        Assert.Contains("Today, dinner", words);
        Assert.DoesNotContain("Tomorrow, lunch", words);
    }

    [Fact]
    public async Task An_event_is_logged_over_the_list_whose_days_are_whole_dates()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = Rest.At("2026-07-01T02:00Z") });
        var page = await browser.PageAsync("/feeding/events");
        Assert.Contains("hx-get=\"/feeding/log/event/panel\"", page);
        Assert.Contains("Wednesday 1 July 2026", Browsing.Words(page));
    }

    [Theory, InlineData("nappy", "Nappy recorded"), InlineData("event", "Event recorded")]
    public async Task What_was_saved_on_its_own_page_is_said(string kind, string said)
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        using var saved = await browser.SubmitAsync(await browser.PageAsync($"/feeding/log/{kind}"), "log-" + kind, kind == "nappy" ? ("wet", "1") : ("title", "First laugh"));
        Assert.Contains(said, Browsing.Words(await browser.PageAsync(saved.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task The_latest_are_of_three_whole_days()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Event>("events", new Event { Title = "Rolled over", Category = EventCategory.Milestone, Time = Rest.Ago(71.8) });
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = Rest.Ago(72.2) });
        var words = Browsing.Words(await browser.PageAsync("/feeding/today"));
        Assert.Contains("Rolled over", words);
        Assert.DoesNotContain("First laugh", words);
    }

    [Fact]
    public async Task More_has_the_age_to_the_day_and_counts_feeds_with_notes()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var born = DateOnly.FromDateTime(Now).AddMonths(-7).AddDays(-12);
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", BirthDate = $"{born:yyyy-MM-dd}" });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, Time = Rest.Ago(24 * 20) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Notes = "Sleepy", Time = Rest.Ago(24 * 10) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(24 * 10) });
        var words = Browsing.Words(await browser.PageAsync("/feeding/more"));
        Assert.Matches("7 months, 1[0-3] days old", words);
        Assert.Contains("1 feed with notes in 90 days", words);
    }

    [Fact]
    public async Task Tags_that_arent_shown_are_counted()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            foreach (var kind in (string[])["Dairy", "Meat", "Fruit", "Grain", "Legume"]) db.FoodClassifications.Add(new() { Name = kind });
            await db.SaveChangesAsync(Ct);
        }

        var kinds = (await api.GetAsync<ListFoodKindsResponse>("food-kinds")).Kinds;
        var food = await api.PostAsync<Food>("foods", new Food { Name = "Stew", Tier = FoodTier.Ingredient, KindIds = { kinds.Select(k => k.Id) } });
        Assert.Contains("+2", Browsing.Words(await browser.PageAsync("/feeding/foods")));
        var about = Browsing.Words(await browser.PageAsync($"/feeding/foods/{food.Id}"));
        Assert.All(kinds, k => Assert.Contains(k.Name, about));
    }

    [Fact]
    public async Task A_medicines_rule_is_in_the_list_without_opening_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Nurofen", IntervalHours = 6 });
        var folded = Browsing.Words(Regex.Replace(await browser.PageAsync("/feeding/medicines"), "<details.*?</details>", "", RegexOptions.Singleline));
        Assert.Contains("At least 4h apart, at most 4 in 24h", folded);
        Assert.Contains("At least 6h apart", folded);
    }

    [Fact]
    public async Task A_share_of_days_is_rounded()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // 20 of 30 days is 66.7 percent.
        for (var n = 0; n < 20; n++) await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(24 * n + 0.01) });
        Assert.Contains("67%", Browsing.Words(await browser.PageAsync("/feeding/vitamin-d")));
    }

    [Fact]
    public async Task Days_with_nothing_arent_drawn_and_own_dates_begin_with_a_fortnight()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.At("2026-07-01T23:00Z") });
        foreach (var view in (string[])["list", "ribbon", "lanes"])
            Assert.Equal(["2026-07-02"], Regex.Matches(await browser.PageAsync($"/feeding/timeline?day=2026-07-05&view={view}"), "<section data-day=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
        var today = DateOnly.FromDateTime(Now);
        Assert.Contains($"from={today.AddDays(-13):yyyy-MM-dd}", await browser.PageAsync("/feeding/timeline"));
    }

    /// <summary>Counted from the day each was over the most, however many medicines were.</summary>
    [Fact]
    public async Task Two_medicines_over_on_one_day_are_one_day()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        foreach (var name in (string[])["Panadol", "Nurofen"])
        {
            var id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = name, IntervalHours = 1, MaxDoses = 1, PeriodHours = 2, Active = true })).Id;
            var noon = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(Now.Date.AddDays(-1).AddHours(12), DateTimeKind.Unspecified), Sydney);
            foreach (var minutes in (int[])[0, 30]) await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(noon.AddMinutes(minutes)) });
        }

        Assert.Contains("More than allowed on 1 day", Browsing.Words(await browser.PageAsync("/feeding/charts/medicines")));
    }

    [Fact]
    public async Task Typed_another_way_yoghurt_is_the_one_there_is()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var yoghurt = await api.FoodAsync("Natural yoghurt");
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", NewFoods = { new NewFood { Name = "natural  Yogurt" } } });
        Assert.Equal(yoghurt.Id, Assert.Single((await api.GetAsync<ListFoodsResponse>("foods?time_zone=Australia/Sydney")).Foods, f => f.Name.Contains("og", StringComparison.Ordinal) && f.Name.StartsWith("Nat", StringComparison.OrdinalIgnoreCase)).Id);
    }

    /// <summary>A spreadsheet can add them up and put them in order. The page's own table is for reading.</summary>
    [Fact]
    public void Figures_are_for_a_spreadsheet()
    {
        var (columns, rows) = ChartFigures.For(["Day", "Night", "Longest", "Most in one period", "Notes", "°C"],
        [
            ["28/12/2026, so far", "6h 20m", "–", "2 in 24h of 4", "6h 20m said", "37.0"],
            ["27/12/2026", "45m", "2h", "1 in 24h", "–", "38.5"],
        ]);
        Assert.Equal(["Day", "Night, minutes", "Longest, minutes", "Most in one period", "Most in one period, hours", "Most in one period, allowed", "Notes", "°C"], columns);
        Assert.Equal(["2026-12-28", "380", "", "2", "24", "4", "6h 20m said", "37.0"], rows[0]);
        Assert.Equal(["2026-12-27", "45", "120", "1", "24", "", "", "38.5"], rows[1]);
        Assert.Equal(["2026-12-28 09:05"], ChartFigures.For(["When"], [["28/12/2026 09:05"]]).Rows[0]);
    }

    [Fact]
    public async Task Everything_is_said_to_be_more_than_can_come_back()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        Assert.Contains("Only feeds, nappies, measurements, sleeps and events can be brought in again", Browsing.Words(await browser.PageAsync("/feeding/files")));
    }

    [Fact]
    public async Task A_temperatures_scale_doesnt_make_a_little_look_like_a_lot()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 36.9, Time = Rest.Ago(5) });
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37.1, Time = Rest.Ago(2) });
        Assert.Matches("class=\"tick\" style=\"bottom:0%\"><b>35</b>", await browser.PageAsync("/feeding/charts/temperature"));
    }

    [Fact]
    public async Task A_figure_nobody_measured_isnt_offered()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.DoesNotContain("data-from=\"3.5\"", await browser.PageAsync("/feeding/log/measurement"));
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6.2, Time = Rest.Ago(50) });
        Assert.Contains("data-from=\"6.2\"", await browser.PageAsync("/feeding/log/measurement"));
    }
}
