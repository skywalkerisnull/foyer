using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Services;
using Feeding.Services.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public class FormulaTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static Task<FormulaGuide> GuideAsync(HttpClient api, string query = "") => api.GetAsync<FormulaGuide>("formula-guide" + query);

    [Theory]
    [InlineData(0, 150, 900, 130)]
    [InlineData(2, 150, 900, 130)]
    [InlineData(3, 120, 720, 105)]
    [InlineData(5, 120, 720, 105)]
    [InlineData(6, 100, 600, 85)]
    [InlineData(11, 100, 600, 85)]
    public async Task The_published_amounts_by_age(int months, int perKg, int perDay, int perFeed)
    {
        var (app, _, api) = await OpenAsync();
        await using var __ = app;
        var guide = await GuideAsync(api, $"?weight_kg=6&age_months={months}");
        // Seven feeds a day, to the nearest 5 mL.
        Assert.Equal((perKg, perDay, perFeed, FormulaGuideState.Ready), (guide.MlPerKg, guide.MlPerDay, guide.MlPerFeed, guide.State));
    }

    [Fact]
    public async Task Queenslands_table_is_worked_out_for_this_baby()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var page = await browser.PageAsync("/feeding/formula?weight_kg=7&age_months=4");
        // The amount isn't the baby's own, and says whose it is.
        var worked = Browsing.Words(System.Text.RegularExpressions.Regex.Match(page, "(?s)<p class=\"tried\".*?</p>").Value);
        Assert.Contains("For 7 kg and 4 months, as typed above", worked);
        Assert.DoesNotContain("As saved", worked);
        Assert.Matches("5 days to 3 months 150 1050 mL 3 to 6 months \\(now\\) 120 840 mL 6 to 12 months 100 700 mL", Browsing.Words(page));
        Assert.Contains("Children's Health Queensland", Browsing.Words(page));
        Assert.Contains("90 to 120 mL from 6 to 12 months", Browsing.Words(page));
        Assert.DoesNotContain("(now)", Browsing.Words(await browser.PageAsync("/feeding/formula?weight_kg=9&age_months=12")));
    }

    [Fact]
    public async Task Says_nothing_it_cant_support()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.Equal((FormulaGuideState.NoWeight, 0), await GuideAsync(api) is var none ? (none.State, none.MlPerFeed) : default);
        Assert.Contains("Record a weight", Browsing.Words(await browser.PageAsync("/feeding/formula")));
        Assert.Equal((FormulaGuideState.TooOld, 0), await GuideAsync(api, "?weight_kg=9&age_months=12") is var old ? (old.State, old.MlPerFeed) : default);
        Assert.Contains("12 months", Browsing.Words(await browser.PageAsync("/feeding/formula?weight_kg=9&age_months=12")));
        // Born today, as far as anything says: the first days build up, and aren't by weight.
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 3.4, Time = Rest.Ago(24) });
        Assert.Equal((FormulaGuideState.FirstDays, 0), await GuideAsync(api) is var born ? (born.State, born.MlPerFeed) : default);
        Assert.Equal(["age_months", "weight_kg"], (await api.RefusedAsync(HttpMethod.Get, "formula-guide?weight_kg=7800&age_months=-1")).Keys.Order());
        // Nonsense in the page's address is said, not an error.
        Assert.Contains("Use 0.3 to 40 kg", Browsing.Words(await browser.PageAsync("/feeding/formula?weight_kg=7800")));
    }

    [Fact]
    public async Task From_the_latest_weight_without_clothes_and_says_when_its_old()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 3.4, Time = Rest.Ago(24 * 130) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, LengthCm = 60, Time = Rest.Ago(24 * 45) });
        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 37 });
        var guide = await GuideAsync(api);
        Assert.Equal((6, 4, 120), (guide.WeightKg, guide.AgeMonths, guide.MlPerKg));
        var words = Browsing.Words(await browser.PageAsync("/feeding/formula"));
        Assert.Contains("105 mL", words);
        Assert.Contains("45 days ago", words);
        Assert.Contains("Weigh again", words);
        // Where a feed is logged there's no room to say how old it is, so it isn't offered there.
        Assert.DoesNotContain("The guide is", Browsing.Words(await browser.PageAsync("/feeding/log/feed")));
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6.6, Time = Rest.Ago(24 * 20) });
        Assert.Contains("The guide is 115 mL a feed", Browsing.Words(await browser.PageAsync("/feeding/log/feed")));
    }

    [Theory]
    [InlineData(38)]
    [InlineData(2)]
    public async Task A_weight_that_doesnt_fit_the_one_before_is_never_advice(double kg)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 3.4, Time = Rest.Ago(24 * 30) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = kg });
        Assert.Equal((FormulaGuideState.CheckWeight, 0), await GuideAsync(api) is var guide ? (guide.State, guide.MlPerFeed) : default);
        Assert.Contains("Check the weight", Browsing.Words(await browser.PageAsync("/feeding/formula")));
        Assert.DoesNotContain("The guide is", Browsing.Words(await browser.PageAsync("/feeding/log/feed")));
    }

    [Theory]
    [InlineData("?weight_kg=38&age_months=1", FormulaGuideState.CheckWeight)]
    [InlineData("?weight_kg=1.2&age_months=8", FormulaGuideState.CheckWeight)]
    [InlineData("?weight_kg=5.5&age_months=0", FormulaGuideState.Ready)]
    [InlineData("?weight_kg=1.9&age_months=1", FormulaGuideState.Ready)]
    [InlineData("?weight_kg=13&age_months=9", FormulaGuideState.Ready)]
    public async Task Nor_is_one_no_baby_of_that_age_has(string query, FormulaGuideState state)
    {
        var (app, _, api) = await OpenAsync();
        await using var __ = app;
        Assert.Equal(state, (await GuideAsync(api, query)).State);
    }

    [Fact]
    public async Task A_newborn_said_to_be_0_months_is_still_in_the_first_days()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 3.4, Time = Rest.Ago(20) });
        Assert.Equal(FormulaGuideState.FirstDays, (await GuideAsync(api, "?age_months=0")).State);
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 3.3, Time = Rest.Ago(24 * 10) });
        Assert.Contains("from 5 days old", Browsing.Words(await browser.PageAsync("/feeding/formula")));
    }

    [Fact]
    public async Task Age_is_from_the_date_of_birth_on_the_profile()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var profile = scope.ServiceProvider.GetRequiredService<BabyProfileService>();
        // First weighed at home a month ago, but four months old.
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, Time = Rest.Ago(24 * 30) });
        Assert.Contains("no date of birth", Browsing.Words(await browser.PageAsync("/feeding/formula")));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Australia/Sydney"));
        await profile.SaveAsync(new() { Name = "Robin", DateOfBirth = today.AddMonths(-4) });
        var guide = await GuideAsync(api, "?time_zone=Australia/Sydney");
        Assert.Equal((4, 120, 720), (guide.AgeMonths, guide.MlPerKg, guide.MlPerDay));
        var words = Browsing.Words(await browser.PageAsync("/feeding/formula"));
        Assert.Contains("from the date of birth", words);
        Assert.Contains("120 mL for each kg a day at 4 months", words);
        // Five days old today is no longer the first days; four is.
        await profile.SaveAsync(new() { DateOfBirth = today.AddDays(-5) });
        Assert.Equal(FormulaGuideState.Ready, (await GuideAsync(api, "?time_zone=Australia/Sydney")).State);
        await profile.SaveAsync(new() { DateOfBirth = today.AddDays(-4) });
        Assert.Equal(FormulaGuideState.FirstDays, (await GuideAsync(api, "?time_zone=Australia/Sydney")).State);
        await profile.SaveAsync(new() { DateOfBirth = today.AddMonths(-12) });
        Assert.Equal(FormulaGuideState.TooOld, (await GuideAsync(api, "?time_zone=Australia/Sydney")).State);
    }

    [Fact]
    public async Task Whats_tried_is_what_would_be_saved_and_isnt_kept()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var saved = (await GuideAsync(api)).Settings;
        const string Baby = "weight_kg=6.35&age_months=4";
        foreach (var (schedule, by, round) in (ValueTuple<string, int, int>[])[("schedule=feeds&feeds_per_day=8", 0, 5), ("schedule=feeds&feeds_per_day=6.5", 35, 1), ("schedule=hours&hours_between_feeds=2.5&feeds_per_day=9", -10, 10), ("schedule=hours&hours_between_feeds=3.5", -50, 5), ("schedule=feeds&feeds_per_day=1", 50, 1)])
        {
            var page = await browser.PageAsync($"/feeding/formula?{Baby}&{schedule}&adjustment_percent={by}&round_to_ml={round}&suggest=true");
            Assert.Equal(saved, (await GuideAsync(api)).Settings);
            Assert.Contains("Not saved yet", Browsing.Words(page));
            // Saved, the API works out the same.
            using (await browser.SubmitAsync(page, "formula")) { }
            var now = await GuideAsync(api, "?" + Baby);
            Assert.Equal(by, now.Settings.AdjustmentPercent);
            Assert.Contains($"About {now.MlPerFeed} mL a feed {now.MlPerDay} mL a day over", Browsing.Words(page));
            await api.PutAsync<Feeding.Contracts.V1.FormulaSettings>("formula-guide/settings", saved);
        }

        // What's already saved isn't said not to be.
        Assert.DoesNotContain("Not saved yet", Browsing.Words(await browser.PageAsync($"/feeding/formula?{Baby}&schedule=feeds&feeds_per_day=7&adjustment_percent=0&round_to_ml=5&suggest=true")));
        // Nothing is worked out from what couldn't be saved.
        var wrong = await browser.PageAsync($"/feeding/formula?{Baby}&schedule=feeds&feeds_per_day=0&adjustment_percent=0&round_to_ml=5&suggest=true");
        Assert.Matches("id=\"feeds_per_day-error\"[^>]*>Use 1 to 24", wrong);
        Assert.Contains("Not worked out", Browsing.Words(wrong));
        foreach (var odd in (string[])["adjustment_percent=80&round_to_ml=5", "adjustment_percent=0&round_to_ml=0", "adjustment_percent=x&round_to_ml=5"])
            Assert.Contains("Not worked out", Browsing.Words(await browser.PageAsync($"/feeding/formula?{Baby}&schedule=feeds&feeds_per_day=7&{odd}")));
    }

    [Fact]
    public async Task Without_javascript_it_can_be_seen_before_its_saved()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, Time = Rest.Ago(24 * 20) });
        using var seen = await browser.SubmitAsync(await browser.PageAsync("/feeding/formula"), "formula", ("adjustment_percent", "-10"), ("see", "yes"));
        var words = Browsing.Words(await seen.Content.ReadAsStringAsync(Ct));
        Assert.Contains("About 115 mL a feed", words);
        Assert.Contains("Not saved yet", words);
        Assert.Equal(0, (await GuideAsync(api)).Settings.AdjustmentPercent);
    }

    /// <summary>Today's app has the switch, and it changes nothing there.</summary>
    [Fact]
    public async Task More_or_less_than_the_guide_can_leave_expressed_milk_alone()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PutAsync<Feeding.Contracts.V1.FormulaSettings>("formula-guide/settings", new Feeding.Contracts.V1.FormulaSettings { FeedsPerDay = 6, AdjustmentPercent = -10, RoundToMl = 5, Suggest = true });
        const string Baby = "?weight_kg=6&age_months=4";
        Assert.Equal((true, 110, 110), await GuideAsync(api, Baby) is var both ? (both.Settings.AdjustExpressed, both.MlPerFeed, both.ExpressedMlPerFeed) : default);
        var page = await browser.PageAsync("/feeding/formula");
        Assert.Equal("true", Browsing.Form(page, "formula").Fields["adjust_expressed"]);
        // Seen first and then saved, from a page from before the switch was here, it stays as it was.
        using (var seen = await browser.SubmitAsync(page, "formula", ("asks_expressed", null), ("adjust_expressed", null), ("see", "yes")))
            Assert.Equal("true", Browsing.Form(await seen.Content.ReadAsStringAsync(Ct), "formula").Fields.GetValueOrDefault("adjust_expressed"));
        using (await browser.SubmitAsync(page, "formula", ("adjust_expressed", null))) { }
        Assert.Equal((false, 110, 120), await GuideAsync(api, Baby) is var one ? (one.Settings.AdjustExpressed, one.MlPerFeed, one.ExpressedMlPerFeed) : default);
        // Left out, by a tool or a page from before it was here, it stays.
        await api.PutAsync<Feeding.Contracts.V1.FormulaSettings>("formula-guide/settings", new Feeding.Contracts.V1.FormulaSettings { FeedsPerDay = 6, AdjustmentPercent = -10, RoundToMl = 5, Suggest = true });
        Assert.False((await GuideAsync(api)).Settings.AdjustExpressed);
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/formula"), "formula", ("asks_expressed", null), ("adjust_expressed", null))) { }
        Assert.False((await GuideAsync(api)).Settings.AdjustExpressed);
        // Said where the amount is, as the two aren't the same.
        Assert.Contains("Expressed milk: about 120 mL a feed, without the -10%", Browsing.Words(await browser.PageAsync("/feeding/formula" + Baby)));
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/formula"), "formula", ("adjust_expressed", "true"))) { }
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/formula"), "formula", ("asks_expressed", null), ("adjust_expressed", null))) { }
        Assert.True((await GuideAsync(api)).Settings.AdjustExpressed);
        Assert.DoesNotContain("Expressed milk: about", Browsing.Words(await browser.PageAsync("/feeding/formula" + Baby)));
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/formula"), "formula", ("adjust_expressed", null))) { }
        await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<BabyProfileService>().SaveAsync(new() { DateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-4).AddDays(-3) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, Time = Rest.Ago(24) });
        var feed = Browsing.Words(await browser.PageAsync("/feeding/log/feed"));
        var guide = await GuideAsync(api);
        Assert.NotEqual(guide.MlPerFeed, guide.ExpressedMlPerFeed);
        Assert.Contains($"The guide is {guide.MlPerFeed} mL a feed", feed);
        Assert.Contains($"The formula guide is {guide.ExpressedMlPerFeed} mL a feed", feed);
    }

    [Fact]
    public async Task Its_settings_are_todays_apps_and_keep_what_isnt_here()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<FormulaSettingsService>();
        await settings.SaveSettingsAsync(new() { UseCustomFeedingSchedule = true, HoursBetweenFeeds = 4, AdjustmentPercentage = -10, UseOlderGuidelines = true, Notes = "Kept" });
        var guide = await GuideAsync(api, "?weight_kg=6&age_months=4");
        // Every four hours is six feeds: 648 a day, 108 a feed.
        Assert.Equal((6, -10, 648, 110), (guide.Settings.FeedsPerDay, guide.Settings.AdjustmentPercent, guide.MlPerDay, guide.MlPerFeed));

        Assert.Equal(4, guide.Settings.HoursBetweenFeeds);

        var page = await browser.PageAsync("/feeding/formula");
        // Said in hours there, so it is here, and stays so.
        Assert.Equal(("hours", "4"), Browsing.Form(page, "formula").Fields is var held ? (held["schedule"], held["hours_between_feeds"]) : default);
        using (var refused = await browser.SubmitAsync(page, "formula", ("hours_between_feeds", "30"))) Assert.Matches("id=\"hours_between_feeds-error\"[^>]*>Use 1 to 24 hours", await refused.Content.ReadAsStringAsync(Ct));
        using (await browser.SubmitAsync(page, "formula", ("hours_between_feeds", "2.5"))) { }
        Assert.Equal((null, 2.5m), await settings.GetSettingsAsync() is var hourly ? (hourly.FeedsPerDay, hourly.HoursBetweenFeeds) : default);
        Assert.Equal(9.6, (await GuideAsync(api)).Settings.FeedsPerDay, 3);
        using (var refused = await browser.SubmitAsync(page, "formula", ("schedule", "feeds"), ("feeds_per_day", "0"))) Assert.Matches("id=\"feeds_per_day-error\"[^>]*>Use 1 to 24", await refused.Content.ReadAsStringAsync(Ct));
        using (await browser.SubmitAsync(page, "formula", ("schedule", "feeds"), ("feeds_per_day", "8"), ("adjustment_percent", "5"), ("round_to_ml", "10"), ("suggest", null))) { }
        var saved = await settings.GetSettingsAsync();
        Assert.Equal((true, 8m, null, 5m, 10m, false, true, "Kept"),
            (saved.UseCustomFeedingSchedule, saved.FeedsPerDay, saved.HoursBetweenFeeds, saved.AdjustmentPercentage, saved.RoundToNearest, saved.ShowSuggestedPillOnFeedSheet, saved.UseOlderGuidelines, saved.Notes));
    }
}
