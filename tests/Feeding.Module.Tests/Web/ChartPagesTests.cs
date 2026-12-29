using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Module.Tests.Api;
using Feeding.Module.Web;
using Feeding.Services;
using Feeding.Services.Ui;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public partial class ChartPagesTests(Containers containers)
{
    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    [GeneratedRegex("class=\"slot\" data-say=\"([^\"]*)\"")]
    private static partial Regex Slot { get; }

    [Fact]
    public async Task Every_chart_opens_with_nothing_recorded_and_says_so()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var list = await browser.PageAsync("/feeding/charts");
        foreach (var (name, title, _) in ChartAt.All)
        {
            Assert.Contains($"href=\"/feeding/charts/{name}\"", list);
            foreach (var range in (string[])["", "?range=year"])
            {
                var page = await browser.PageAsync($"/feeding/charts/{name}{range}");
                Assert.Contains($"<h1>{title}</h1>", page);
                Assert.DoesNotContain("class=\"area\"", page);
                Assert.Matches("No |Nothing |none", Browsing.Words(page));
            }
        }

        using var wrong = await browser.GetAsync("/feeding/charts/nonsense", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        // An address someone has changed is the usual chart, not an error.
        Assert.Contains("aria-current=\"page\"", await browser.PageAsync("/feeding/charts/sleep?range=9999&view=x&to=31/12/9999"));
    }

    [Fact]
    public async Task A_day_with_nothing_is_a_gap_and_today_isnt_in_the_average()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var noon = DateTime.UtcNow.Date.AddHours(2);
        foreach (var (days, ml) in new[] { (2, 600), (4, 800) }) await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = ml, Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(noon.AddDays(-days)) });
        await api.PostAsync<Feed>("feeds", new Feed { Ebm = true, EbmMl = 50 });
        var page = await browser.PageAsync("/feeding/charts/intake");
        Assert.Contains("700 mL a day", Browsing.Words(page));
        var slots = Slot.Matches(page).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal((7, 4), (slots.Count, slots.Count(s => s.EndsWith("nothing recorded", StringComparison.Ordinal))));
        Assert.Equal("Today so far: 50 mL: 50 expressed, 0 formula", slots[^1]);
        // The same figures are in the table, newest first.
        Assert.Matches("<td>50</td>\\s*<td>0</td>\\s*<td>50</td>", page);
        // The week before is empty, and there's a way back.
        var earlier = await browser.PageAsync(WebUtility.HtmlDecode(Regex.Match(page, "href=\"([^\"]*to=[^\"]*)\">Earlier").Groups[1].Value));
        Assert.Contains("No feeds recorded", Browsing.Words(earlier));
        Assert.Contains(">Later</a>", earlier);
        // A year is by week, each the average of its days.
        var year = Slot.Matches(await browser.PageAsync("/feeding/charts/intake?range=year")).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(52, year.Count);
        Assert.Contains(year, s => s.EndsWith(" a day", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Too_much_of_a_medicine_is_said_in_words()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 2, PeriodHours = 24, Active = true });
        foreach (var hours in (double[])[60, 50, 45]) await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(hours) });
        foreach (var view in (string[])["", "?view=each"])
        {
            var words = Browsing.Words(await browser.PageAsync("/feeding/charts/medicines" + view));
            Assert.Contains("More than allowed on 1 day", words);
            Assert.Contains("2 allowed", words);
            if (view.Length > 0) Assert.Contains("3 in 24h of 2", words);
        }
    }

    [Fact]
    public async Task Medicines_are_on_one_chart_or_have_one_each()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.Contains("No medicines given in this time.", Browsing.Words(await browser.PageAsync("/feeding/charts/medicines")));
        var ids = new List<int>();
        foreach (var (name, most, active) in new[] { ("Panadol", 4, true), ("Nurofen", 3, true), ("Iron", 0, true), ("Old drops", 0, false) })
        {
            var medicine = new Medicine { Name = name, IntervalHours = 1, Active = active };
            if (most > 0) (medicine.MaxDoses, medicine.PeriodHours) = (most, 24);
            ids.Add((await api.PostAsync<Medicine>("medicines", medicine)).Id);
        }

        Assert.Contains("3 medicines are active", Browsing.Words(await browser.PageAsync("/feeding/charts/medicines")));
        // Noon the day before yesterday, whatever the time is now.
        var (zone, today) = Today();
        var noon = LocalTimes.StartOf(today.AddDays(-2), zone).AddHours(12);
        foreach (var (medicine, hour) in new[] { (0, 0), (0, 4), (0, 8), (1, 2), (1, 6) })
            await api.PostAsync<Dose>("doses", new Dose { MedicineId = ids[medicine], Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(noon.AddHours(hour)) });

        var page = await browser.PageAsync("/feeding/charts/medicines");
        Assert.Single(Regex.Matches(page, "class=\"area\""));
        Assert.Contains(Slot.Matches(page), m => m.Groups[1].Value.EndsWith(": Nurofen 2 of 3, Panadol 3 of 4", StringComparison.Ordinal));
        var words = Browsing.Words(page);
        Assert.Matches("Active medicines 3 Busiest Panadol, 3 in 24h", words);
        Assert.Contains("4 allowed: Panadol", words);
        Assert.Contains("3 allowed: Nurofen", words);
        Assert.Matches("<th scope=\"col\">Nurofen, most in 24h</th>\\s*<th scope=\"col\">Panadol, most in 24h</th>", page);
        Assert.Matches("<td>2</td>\\s*<td>3</td>", page);
        // One turned off takes its limit with it, and the other keeps its colour.
        var colour = Regex.Match(page, $"id=\"show-m{ids[1]}\"[^>]*><i class=\"block\" style=\"--c1:var\\((--k-med\\d)\\)").Groups[1].Value;
        Assert.NotEqual("", colour);
        page = await browser.PageAsync($"/feeding/charts/medicines?off=m{ids[0]}");
        Assert.Contains($"class=\"plot\" style=\"--c1:var({colour});\"", page);
        Assert.Contains("Busiest Nurofen, 2 in 24h", Browsing.Words(page));
        Assert.DoesNotContain("4 allowed", Browsing.Words(page));
        Assert.Equal(2, Regex.Count(await browser.PageAsync("/feeding/charts/medicines?view=each"), "class=\"area\""));
        // Over many days there are never too many bars to see.
        foreach (var range in (string[])["90", "year"]) Assert.InRange(Slot.Count(await browser.PageAsync($"/feeding/charts/medicines?range={range}")), 12, 32);
    }

    [Fact]
    public async Task More_medicines_than_can_be_told_apart_are_the_ones_given_most()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        for (var n = 1; n <= 6; n++)
        {
            var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = $"Medicine {n}", IntervalHours = 1, Active = true });
            for (var dose = 0; dose < (n == 2 ? 1 : 2); dose++) await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(30 + dose) });
        }

        var page = await browser.PageAsync("/feeding/charts/medicines");
        var colours = Regex.Matches(page, "id=\"show-m\\d+\"[^>]*><i class=\"block\" style=\"--c1:var\\((--k-med\\d)\\)").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal((5, 5), (colours.Count, colours.Distinct().Count()));
        Assert.Contains("Medicine 2 is under One each", Browsing.Words(page));
        // Not drawn here, and still in the figures.
        Assert.Contains("Medicine 2, most in 24h", page);
    }

    [Fact]
    public async Task A_fever_is_marked_and_a_year_of_temperatures_is_all_there()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        foreach (var (days, c) in new[] { (300, 38.6), (100, 37.1), (1, 36.8) }) await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = c, Time = Rest.Ago(24 * days) });
        var page = await browser.PageAsync("/feeding/charts/temperature?range=year");
        Assert.Equal(3, Regex.Count(page, "class=\"dot\""));
        Assert.Contains("38.6 °C at the highest", Browsing.Words(page));
        Assert.Contains("A fever is 38 °C or more", Browsing.Words(page));
    }

    [Fact]
    public async Task Growth_says_what_it_needs_then_has_the_curves()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6.4, Time = Rest.Ago(24) });
        var page = await browser.PageAsync("/feeding/charts/growth");
        Assert.Contains("Put the date of birth", Browsing.Words(page));
        Assert.Equal((1, 0), (Regex.Count(page, "class=\"dot\""), Regex.Count(page, "class=\"curve")));
        using var scope = app.Services.CreateScope();
        var profile = scope.ServiceProvider.GetRequiredService<BabyProfileService>();
        await profile.SaveAsync(new() { DateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-92)) });
        Assert.Contains("Boys and girls have different standards", Browsing.Words(await browser.PageAsync("/feeding/charts/growth")));
        await profile.SaveAsync(new() { DateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-92)), Sex = "male" });
        page = await browser.PageAsync("/feeding/charts/growth?range=6");
        Assert.Equal(5, Regex.Count(page, "class=\"curve"));
        Assert.Matches("6.4 kg, 5[0-4](th|st|nd|rd) percentile", Browsing.Words(page));
        Assert.Equal(["3rd", "25th", "50th", "75th", "97th"], Named(page));
        Assert.Contains("The 3rd, 50th and 97th percentiles are the WHO's. The 25th and 75th are worked out from its figures.", Browsing.Words(page));
        Assert.Equal(["3rd", "15th", "50th", "85th", "97th"], Named(await browser.PageAsync("/feeding/charts/growth?range=6&view=outer")));

        static IEnumerable<string> Named(string page) => Regex.Matches(page, "class=\"name\"[^>]*>([^<]*)<").Select(m => m.Groups[1].Value);
    }

    [Fact]
    public void The_quarter_lines_are_the_WHOs_own_at_every_age()
    {
        foreach (var what in Enum.GetValues<GrowthStandard.Of>())
            foreach (var girl in (bool[])[true, false])
                foreach (var age in GrowthStandard.AgesInMonths)
                {
                    double At(double z) => Math.Round(GrowthStandard.At(what, girl, age, z), 4);
                    var (low, high) = ChartMaker.Quarters(At(-1.036433), At(0), At(1.036433));
                    Assert.InRange(low / GrowthStandard.At(what, girl, age, -0.674490), 0.9998, 1.0002);
                    Assert.InRange(high / GrowthStandard.At(what, girl, age, 0.674490), 0.9998, 1.0002);
                }
    }

    [Fact]
    public async Task Growths_figures_have_a_row_for_each_check_up()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // Two of them one after the other at the clinic, and a second weight the same day.
        foreach (var m in new[]
        {
            new Measurement { WeightKg = 6.4, LengthCm = 62.5, Time = Rest.At("2026-03-10T01:00Z") }, new Measurement { HeadCm = 41.2, Time = Rest.At("2026-03-10T01:05Z") },
            new Measurement { WeightKg = 6.5, Time = Rest.At("2026-03-10T06:00Z") }, new Measurement { WeightKg = 7.1, Time = Rest.At("2026-04-10T01:00Z") },
        }) await api.PostAsync<Measurement>("measurements", m);
        using var figures = await browser.GetAsync("/feeding/charts/growth/figures", TestContext.Current.CancellationToken);
        var lines = (await figures.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Contains("Weight, kg", lines[0]);
        Assert.Contains("7.1", lines[1]);
        Assert.Matches("17:00.*6.5", lines[2]);
        Assert.Matches("12:00.*6.4.*62.5.*41.2", lines[3]);
    }

    [Theory]
    [InlineData(100, "6", 1)]
    [InlineData(300, "12", 1)]
    [InlineData(425, "24", 1)]
    [InlineData(800, "all", 1)]
    public async Task Growth_opens_on_a_range_that_has_the_latest(int days, string range, int plots)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BabyProfileService>().SaveAsync(new() { DateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days)), Sex = "male" });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 10.1, Time = Rest.Ago(24) });
        var page = await browser.PageAsync("/feeding/charts/growth");
        Assert.Matches($"range={range}&amp;view=quarters\"[^>]*aria-current=\"page\"", page);
        Assert.Equal(plots, Regex.Count(page, "class=\"area\""));
        Assert.Equal(range == "all", Browsing.Words(page).Contains("The standards here stop at 2 years", StringComparison.Ordinal));
        // One that's chosen is kept, and says what it leaves out.
        if (days == 425) Assert.Contains("1 later is in a longer range", Browsing.Words(await browser.PageAsync("/feeding/charts/growth?range=12")));
    }

    [Fact]
    public async Task A_year_is_weekly_averages_with_the_edges_right()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (zone, today) = Today();
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            // 364 days ago is out and 363 is in. The first week has two days with any.
            foreach (var (ago, ml) in new[] { (364, 999), (363, 300), (360, 100), (10, 500) }) db.Add(new FeedingEntry { DateTime = LocalTimes.StartOf(today.AddDays(-ago), zone).AddHours(1), IsIF = true, AmountFormula = $"{ml}" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var page = await browser.PageAsync("/feeding/charts/intake?range=year");
        var slots = Slot.Matches(page).Select(m => m.Groups[1].Value).ToList();
        Assert.EndsWith(": 200 mL: 0 expressed, 200 formula a day", slots[0]);
        Assert.Equal(2, slots.Count(s => s.EndsWith(" a day", StringComparison.Ordinal)));
        Assert.Contains("300 mL a day", Browsing.Words(page));
    }

    [Fact]
    public async Task What_each_page_says_of_the_day()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var (zone, today) = Today();
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            foreach (var n in new[] { 1, 2 })
            {
                var day = LocalTimes.StartOf(today.AddDays(-n), zone);
                db.AddRange(new FeedingEntry { DateTime = day.AddHours(1), IsBF = true, BFDurationMinutes = 20 }, new FeedingEntry { DateTime = day.AddHours(4), IsIF = true, AmountFormula = "about 60" },
                    new FeedingEntry { DateTime = day.AddHours(5), WetNappies = NappiesType.S, DirtyNappies = NappiesType.L }, new SleepSession { StartTime = day.AddHours(-4), EndTime = day.AddHours(4) });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        async Task<string> Words(string at) => Browsing.Words(await browser.PageAsync("/feeding/charts/" + at));
        Assert.Contains("2 feeds have an amount that can't be read as a number, and aren't counted.", await Words("intake"));
        Assert.Contains("2 feeds a day", await Words("feeds"));
        Assert.Contains("20m a day", await Words("breastfeeding"));
        var nappies = await Words("nappies");
        Assert.Contains("1 wet and 1 dirty a day", nappies);
        Assert.Contains("The bars count every wet nappy, small ones too", nappies);
        // Beside each other for a month, and a plot each when the bars would be too thin, or one is turned off.
        foreach (var (address, heaps, plots) in new[] { ("nappies", true, 1), ("nappies?range=90", false, 2), ("nappies?off=wet", false, 1) })
        {
            var page = await browser.PageAsync("/feeding/charts/" + address);
            Assert.Equal((heaps, plots), (page.Contains("heap side", StringComparison.Ordinal), Regex.Count(page, "class=\"area\"")));
            Assert.Equal(heaps, page.Contains(": 1 wet, 1 dirty", StringComparison.Ordinal));
        }
        Assert.Contains("8h a day", await Words("sleep"));
        Assert.Contains("Most often asleep from 20:00 to 04:00", await Words("sleep?view=hours"));
    }

    [GeneratedRegex("class=\"(dot[^\"]*)\" data-say=\"([^\"]*)\" style=\"left:([\\d.]+)%;bottom:([\\d.]+)%")]
    private static partial Regex Dot { get; }

    /// <summary>Yesterday: a breastfeed at 01:00, a bottle of each at 07:00 and one of formula at 18:00, and a sleep over the midnight before.</summary>
    private static async Task<DateOnly> YesterdayAsync(FeedingApp app)
    {
        var (zone, today) = Today();
        var day = LocalTimes.StartOf(today.AddDays(-1), zone);
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        db.AddRange(new FeedingEntry { DateTime = day.AddHours(1), IsBF = true, BFDurationMinutes = 25 }, new FeedingEntry { DateTime = day.AddHours(7), IsEBM = true, AmountEBM = "40", IsIF = true, AmountFormula = "80" },
            new FeedingEntry { DateTime = day.AddHours(18), IsIF = true, AmountFormula = "120" }, new SleepSession { StartTime = day.AddHours(-2), EndTime = day.AddHours(3.5) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return today.AddDays(-1);
    }

    [Fact]
    public async Task A_mark_for_each_feed_with_its_kinds_own_shape_and_a_row_of_figures()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var yesterday = await YesterdayAsync(app);
        var bottles = await browser.PageAsync("/feeding/charts/intake?view=each");
        Assert.Equal(["dot c2", "dot c3", "dot c3"], Dot.Matches(bottles).Select(m => m.Groups[1].Value));
        Assert.Contains($"{yesterday:dd/MM/yyyy} 07:00: 40 mL expressed", bottles);
        // A feed with a bottle of each is one feed.
        Assert.Contains("120 mL a feed", Browsing.Words(bottles));
        Assert.Matches($"<td>{yesterday:dd/MM/yyyy} 18:00</td>\\s*<td>Formula</td>\\s*<td>120</td>", bottles);

        var breast = await browser.PageAsync("/feeding/charts/breastfeeding?view=each&range=7");
        Assert.Single(Dot.Matches(breast));
        Assert.Matches("Feeds timed 1 .*Shortest 25 min .*Longest 25 min", Browsing.Words(breast));
        Assert.Matches("Feeds timed 1 .*Shortest 25 min", Browsing.Words(await browser.PageAsync("/feeding/charts/breastfeeding")));

        // From 01:00 to 07:00, and to 18:00.
        var gaps = await browser.PageAsync("/feeding/charts/feeds?view=gaps");
        Assert.Equal(2, Dot.Count(gaps));
        Assert.Contains("8h 30m apart on average", Browsing.Words(gaps));
    }

    /// <summary>Three days nobody wrote down aren't one long time without a feed.</summary>
    [Fact]
    public async Task Days_nobody_wrote_down_arent_time_between_feeds()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var yesterday = await YesterdayAsync(app);
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var day = TimeZoneInfo.ConvertTimeToUtc(yesterday.AddDays(-4).ToDateTime(new(7, 0)), TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"));
            db.AddRange(new FeedingEntry { DateTime = day, IsBF = true }, new FeedingEntry { DateTime = day.AddHours(3), IsBF = true });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // 3h, then 6h and 11h yesterday; and one of more than three days.
        var each = await browser.PageAsync("/feeding/charts/feeds?view=gaps");
        Assert.Equal(3, Dot.Count(each));
        Assert.Matches("6h 40m apart on average.*1 gap of more than a day is left out", Browsing.Words(each));
        Assert.Matches("Longest 11h", Browsing.Words(each));
        // 3h on the one day, and between 6h and 11h on the other.
        Assert.Matches("5h 45m apart.*1 gap of more than a day is left out", Browsing.Words(await browser.PageAsync("/feeding/charts/feeds?view=gap")));
    }

    [Fact]
    public async Task The_feed_clock_puts_each_feed_at_its_hour_on_its_day()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await YesterdayAsync(app);
        var page = await browser.PageAsync("/feeding/charts/feeds?view=clock");
        var dots = Dot.Matches(page).Select(m => (Kind: m.Groups[1].Value, Across: m.Groups[3].Value, Up: m.Groups[4].Value)).ToList();
        Assert.Equal(["dot", "dot c2", "dot c3", "dot c3"], dots.Select(d => d.Kind));
        // The sixth of seven rows up is yesterday's. The hours are only looked at when the clocks haven't just changed.
        Assert.All(dots, d => Assert.Equal("78.57", d.Up));
        if (TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney") is var zone && zone.GetUtcOffset(DateTime.UtcNow) == zone.GetUtcOffset(DateTime.UtcNow.AddDays(-2))) Assert.Equal(["4.17", "29.17", "29.17", "75"], dots.Select(d => d.Across));
        Assert.Contains("Breast 25 min", Browsing.Words(page));
    }

    [Fact]
    public async Task Feeds_are_counted_by_kind()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await YesterdayAsync(app);
        var page = await browser.PageAsync("/feeding/charts/feeds");
        Assert.Contains(Slot.Matches(page), m => m.Groups[1].Value.EndsWith("3 feeds: 1 breast, 1 expressed, 2 formula", StringComparison.Ordinal));
        Assert.Contains("A feed of more than one kind is in the bar once for each.", Browsing.Words(page));
        Assert.Matches("--c1:var\\(--k-breast\\);--c2:var\\(--k-ebm\\);--c3:var\\(--k-formula\\)", page);
        foreach (var kind in (string[])["c1", "c2", "c3"]) Assert.Contains($"<i class=\"{kind}\"", page);
    }

    [GeneratedRegex("<polyline class=\"average\" points=\"([^\"]*)\"")]
    private static partial Regex Line { get; }

    [Fact]
    public async Task The_average_line_counts_feeds_and_not_the_kinds_in_them()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var (zone, today) = Today();
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            // Each day: four of breast and formula at once, two of breast alone, and two expressed.
            for (var ago = 1; ago <= 7; ago++)
                for (var n = 0; n < 8; n++)
                    db.Add(new FeedingEntry { DateTime = LocalTimes.StartOf(today.AddDays(-ago), zone).AddHours(4 + 2 * n), IsBF = n < 6, IsIF = n < 4, AmountFormula = n < 4 ? "50" : null, IsEBM = n >= 6, AmountEBM = n >= 6 ? "50" : null });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        foreach (var (off, feeds) in new[] { ("", 8), ("&off=breast", 6), ("&off=ebm", 6), ("&off=formula", 8), ("&off=breast&off=ebm", 4), ("&off=ebm&off=formula", 6) })
        {
            var page = await browser.PageAsync("/feeding/charts/feeds?range=7" + off);
            Assert.Contains("8 feeds a day", Browsing.Words(page));
            // The axis goes to the last of its figures, and the line is that much of the way up.
            var top = Regex.Matches(page, "class=\"tick\" style=\"bottom:[^\"]*\"><b>(\\d+)</b>").Select(m => int.Parse(m.Groups[1].Value)).Max();
            var up = Line.Match(page).Groups[1].Value.Split(' ').Select(p => 100 - double.Parse(p.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture));
            Assert.All(up, u => Assert.InRange(u * top / 100, feeds - 0.05, feeds + 0.05));
        }
    }

    [Theory]
    [InlineData("intake", "ebm", "formula")]
    [InlineData("feeds", "breast", "ebm", "formula")]
    [InlineData("sleep", "night", "nap")]
    public async Task With_everything_turned_off_theres_no_average_line(string name, params string[] parts)
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await YesterdayAsync(app);
        Assert.Matches(Line, await browser.PageAsync($"/feeding/charts/{name}"));
        Assert.Matches(Line, await browser.PageAsync($"/feeding/charts/{name}?off={parts[0]}"));
        Assert.DoesNotMatch(Line, await browser.PageAsync($"/feeding/charts/{name}?{string.Join('&', parts.Select(p => "off=" + p))}"));
    }

    [Fact]
    public async Task Sleeps_views_have_the_names_the_familys_app_gives_them()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var words = Browsing.Words(await browser.PageAsync("/feeding/charts/sleep"));
        Assert.Contains("Longest stretch", words);
        Assert.Contains("24h distribution", words);
    }

    [Fact]
    public async Task A_last_week_with_only_today_in_it_says_so_and_todays_row_isnt_finished()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var (zone, today) = Today();
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.AddRange(new FeedingEntry { DateTime = DateTime.UtcNow, IsIF = true, AmountFormula = "90" }, new FeedingEntry { DateTime = LocalTimes.StartOf(today.AddDays(-20), zone).AddHours(9), IsIF = true, AmountFormula = "100" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // 127 days is eighteen weeks and a day: today is all of the last.
        var days = $"range=own&from={today.AddDays(-126):yyyy-MM-dd}&to={today:yyyy-MM-dd}";
        var last = Slot.Matches(await browser.PageAsync($"/feeding/charts/intake?{days}"))[^1].Groups[1].Value;
        Assert.EndsWith(", only today so far: 90 mL: 0 expressed, 90 formula", last);
        foreach (var address in new[] { $"intake/figures?{days}", "intake/figures?range=7", "feeds/figures?view=count" })
        {
            using var figures = await browser.GetAsync("/feeding/charts/" + address, TestContext.Current.CancellationToken);
            var rows = (await figures.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            // A date a spreadsheet knows, so without the words the page has beside it.
            Assert.StartsWith($"{today:yyyy-MM-dd},", rows[1]);
            Assert.DoesNotContain(rows, r => r.Contains("so far", StringComparison.Ordinal));
        }

        Assert.Contains($"<td>{today:dd/MM/yyyy}, so far</td>", await browser.PageAsync("/feeding/charts/intake"));
    }

    [Fact]
    public async Task Each_days_sleep_is_a_row_split_at_midnight()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var yesterday = await YesterdayAsync(app);
        var page = await browser.PageAsync("/feeding/charts/sleep?view=grid");
        var cells = Regex.Matches(page, "class=\"cell c1\" data-say=\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(6, cells.Count);
        Assert.Contains($"{yesterday.AddDays(-1).ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture)}, 23:00 to 00:00: asleep 60m", cells);
        Assert.Contains($"{yesterday.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture)}, 03:00 to 04:00: asleep 30m", cells);
        Assert.Matches($"<td>{yesterday:dd/MM/yyyy}</td>\\s*<td>3h 30m</td>\\s*<td>60</td>", page);
    }

    [Fact]
    public async Task Whats_turned_off_isnt_drawn_and_is_still_in_the_figures()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await YesterdayAsync(app);
        var page = await browser.PageAsync("/feeding/charts/intake");
        Assert.Contains("class=\"average\"", page);
        var off = WebUtility.HtmlDecode(Regex.Match(page, "id=\"show-ebm\"[^>]*href=\"([^\"]*)\"").Groups[1].Value);
        Assert.EndsWith("&off=ebm", off);
        page = await browser.PageAsync(off);
        Assert.DoesNotContain("<i class=\"c1\"", page);
        Assert.Contains("<i class=\"c2\"", page);
        Assert.Contains("Expressed is hidden: show it", Browsing.Words(page));
        // Said and in the table whichever is drawn.
        Assert.Contains("240 mL: 40 expressed, 200 formula", page);
        Assert.Matches("<td>40</td>\\s*<td>200</td>\\s*<td>240</td>\\s*<td>240</td>", page);
        // And back on again, with the way to go on to another week keeping it.
        Assert.DoesNotContain("off=", Regex.Match(page, "id=\"show-ebm\"[^>]*href=\"([^\"]*)\"").Groups[1].Value);
        Assert.Contains("off=ebm", Regex.Match(page, "href=\"([^\"]*)\">Earlier").Groups[1].Value);
        Assert.DoesNotContain("class=\"average\"", await browser.PageAsync("/feeding/charts/intake?off=average"));
        // Side by side each has a bar of its own, and each has one with nothing turned off.
        Assert.Contains("class=\"heap side\"", await browser.PageAsync("/feeding/charts/intake?view=side"));
    }

    [Fact]
    public async Task Dates_of_ones_own()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var yesterday = await YesterdayAsync(app);
        var page = await browser.PageAsync($"/feeding/charts/intake?range=own&from={yesterday.AddDays(-9):yyyy-MM-dd}&to={yesterday:yyyy-MM-dd}");
        Assert.Equal(10, Slot.Count(page));
        Assert.Contains($"{yesterday.AddDays(-9):dd/MM/yyyy} to {yesterday:dd/MM/yyyy}", page);
        Assert.Contains($"value=\"{yesterday.AddDays(-9):yyyy-MM-dd}\"", page);
        Assert.Contains($"/feeding/charts/intake/figures?range=own&amp;view=total&amp;from={yesterday.AddDays(-9):yyyy-MM-dd}", page);
        using var figures = await browser.GetAsync($"/feeding/charts/intake/figures?range=own&view=total&from={yesterday:yyyy-MM-dd}&to={yesterday:yyyy-MM-dd}", TestContext.Current.CancellationToken);
        Assert.Equal(2, (await figures.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        // Half a year is a bar a week.
        Assert.Equal(26, Slot.Count(await browser.PageAsync($"/feeding/charts/intake?range=own&from={yesterday.AddDays(-181):yyyy-MM-dd}&to={yesterday:yyyy-MM-dd}")));
    }

    [Theory]
    // Back to front, too long, past today, nonsense, and too many to draw each of.
    [InlineData("intake", "", "2026-07-10", "2026-07-01", "2026-07-01", "2026-07-10")]
    [InlineData("intake", "", "2015-01-01", "2026-07-10", "2020-07-06", "2026-07-10")]
    [InlineData("intake", "", "2026-07-18", "2027-01-01", "2026-07-18", "2026-07-20")]
    [InlineData("intake", "", "x", "2026-07-10", "2026-07-04", "2026-07-10")]
    [InlineData("feeds", "clock", "2026-01-01", "2026-07-10", "2026-04-12", "2026-07-10")]
    public void Chosen_dates_are_made_sense_of(string name, string view, string from, string to, string first, string last)
    {
        var at = ChartAt.Of(name, "own", view, to, new(2026, 7, 20), from, ["ebm", "<b>", "ebm"])!;
        Assert.Equal((first, last), ($"{at.First:yyyy-MM-dd}", $"{at.Last:yyyy-MM-dd}"));
        Assert.Equal(["ebm"], at.Off);
    }

    [Fact]
    public async Task All_time_is_from_the_first_recorded_by_month()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney", "--Ecowitt:NurseryChannel=1");
        var browser = await app.SignInAsync("sam");
        var (zone, today) = Today();
        var first = today.AddDays(-900);
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var medicine = new Feeding.Models.Medications.Medicine { Name = "Panadol", IntervalHours = 4, MaxDosesPerPeriod = 4, PeriodHours = 24 };
            // Years apart by more than the API gives at once, with one on each side of where it's asked for in two.
            foreach (var ago in new[] { 900, 450, 449, 451, 3 })
            {
                var day = LocalTimes.StartOf(today.AddDays(-ago), zone);
                // Back from midnight, so it's the same hours by the clock on a day the clocks change.
                var evening = LocalTimes.StartOf(today.AddDays(1 - ago), zone);
                db.AddRange(new FeedingEntry { DateTime = day.AddHours(1), IsBF = true, BFDurationMinutes = 20, IsIF = true, AmountFormula = "100", WetNappies = NappiesType.S }, new SleepSession { StartTime = evening.AddHours(-3), EndTime = evening.AddHours(-1) },
                    new Feeding.Models.Medications.MedicationDose { Medicine = medicine, AdministeredAt = day.AddHours(5) }, new Feeding.Models.Measurements.TemperatureMeasurement { DateTime = day.AddHours(5), TemperatureCelsius = 37 },
                    new Feeding.Models.Environment.EnvironmentReading { RecordedAt = day.AddHours(5), Channel = 1, SensorName = "Nursery", TemperatureCelsius = 20 }, new Feeding.Models.Solids.SolidFoodLog { Food = new() { Name = $"Food {ago}" }, LogDate = today.AddDays(-ago), LoggedAt = day });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<BabyProfileService>().SaveAsync(new() { DateOfBirth = today.AddDays(-905) });
        }

        foreach (var name in (string[])["intake", "feeds", "breastfeeding", "sleep", "nappies", "medicines", "temperature", "nursery"])
        {
            var page = await browser.PageAsync($"/feeding/charts/{name}?range=all");
            Assert.Contains($"{first:dd/MM/yyyy} to {today:dd/MM/yyyy}", page);
            Assert.DoesNotContain(">Earlier<", page);
            Assert.Matches("range=all(&amp;view=\\w+)?\"[^>]*aria-current=\"page\"", page);
            // Everything, once.
            Assert.Equal(5, Regex.Count(page[page.IndexOf("<tbody>", StringComparison.Ordinal)..], "<tr>"));
            // Days without any are gaps, and there's a bar for each month.
            if (Slot.Count(page) is > 0 and var bars) Assert.InRange(bars / Regex.Count(page, "class=\"area\""), 29, 31);
        }

        Assert.Contains("Asleep, by hour", await browser.PageAsync("/feeding/charts/sleep?view=hours&range=all"));
        Assert.Contains("Most often asleep from 21:00 to 23:00", Browsing.Words(await browser.PageAsync("/feeding/charts/sleep?view=hours&range=all")));
        Assert.Contains("Food", Browsing.Words(await browser.PageAsync("/feeding/charts/solids?range=all")));
        using var figures = await browser.GetAsync("/feeding/charts/nappies/figures?range=all", TestContext.Current.CancellationToken);
        Assert.Equal(6, (await figures.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        // The feeds of the last three months are the most to draw each of.
        Assert.Matches("range=90&amp;view=each\"[^>]*aria-current=\"page\"", await browser.PageAsync("/feeding/charts/intake?range=all&view=each"));
    }

    [Fact]
    public async Task All_time_of_a_few_days_is_a_bar_a_day()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await YesterdayAsync(app);
        Assert.Equal(2, Slot.Count(await browser.PageAsync("/feeding/charts/intake?range=all")));
    }

    [Fact]
    public async Task Allergens_are_counted_each_time_theyre_given()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var today = Today().Item2;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var allergen = await db.FoodClassifications.FirstOrDefaultAsync(c => c.Name == "Allergen", TestContext.Current.CancellationToken) ?? new() { Name = "Allergen" };
            var (egg, pear) = (new Feeding.Models.Solids.SolidFood { Name = "Journey egg", Classifications = [allergen] }, new Feeding.Models.Solids.SolidFood { Name = "Journey pear" });
            foreach (var food in new[] { egg, egg, egg, pear, pear }) db.Add(new Feeding.Models.Solids.SolidFoodLog { Food = food, LogDate = today, LoggedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var page = await browser.PageAsync("/feeding/charts/solids");
        Assert.Contains(Slot.Matches(page), m => m.Groups[1].Value.EndsWith(": 2 foods, 1 allergen", StringComparison.Ordinal));
        Assert.Contains(Slot.Matches(page), m => m.Groups[1].Value.EndsWith(": an allergen 3 times", StringComparison.Ordinal));
        Assert.Matches("<td>2</td>\\s*<td>1</td>\\s*<td>3</td>\\s*<td>0</td>", page);
        Assert.Matches("This week 2 foods Allergens given 3 times", Browsing.Words(page));
        Assert.DoesNotContain("an allergen 3 times", await browser.PageAsync("/feeding/charts/solids?off=given"));
        // Opens on a month, and there's a week.
        Assert.Matches("range=30\"[^>]*aria-current=\"page\"", page);
        Assert.Contains("range=7\"", page);
    }

    [Fact]
    public void A_year_of_every_feed_is_three_months_and_chosen_days_move_by_as_many()
    {
        var today = new DateOnly(2026, 7, 20);
        Assert.Equal("90", ChartAt.Of("sleep", "year", "grid", null, today)!.Range);
        var at = ChartAt.Of("intake", "own", null, "2026-07-10", today, "2026-07-06")!;
        Assert.Equal((new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 5)), (at.Moved(-1, today).First, at.Moved(-1, today).Last));
        // Never past today.
        Assert.Equal((new DateOnly(2026, 7, 16), today), (at.Moved(9, today).First, at.Moved(9, today).Last));
    }

    [Fact]
    public async Task The_nursery_over_the_last_24_hours_and_a_temperatures_place()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney", "--Ecowitt:NurseryChannel=1");
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            foreach (var (hours, c) in new[] { (30, 10m), (20, 18m), (2, 22m) }) db.Add(new Feeding.Models.Environment.EnvironmentReading { RecordedAt = DateTime.UtcNow.AddHours(-hours), Channel = 1, SensorName = "Nursery", TemperatureCelsius = c });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var words = Browsing.Words(await browser.PageAsync("/feeding/charts/nursery"));
        Assert.Contains("The last 24 hours", words);
        Assert.Matches("Average 20.0 °C Lowest 18.0 °C Highest 22.0 °C", words);
        Assert.Contains("average of 5 minutes", words);

        await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = 36.9, TemperatureSite = TemperatureSite.Ear, Time = Rest.Ago(30) });
        var page = await browser.PageAsync("/feeding/charts/temperature");
        Assert.Matches("<td>36.9</td>\\s*<td>Ear</td>", page);
        // What's usual for a baby isn't said until there's a source for it. A fever is.
        Assert.DoesNotContain("class=\"usual\"", page);
        Assert.DoesNotContain("Normal", Browsing.Words(page));
        Assert.Contains("Fever, 38 °C", Browsing.Words(page));
    }

    [Fact]
    public async Task The_nurserys_figures_are_of_what_was_read_and_a_chosen_day_is_the_whole_day()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney", "--Ecowitt:NurseryChannel=1");
        var browser = await app.SignInAsync("sam");
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            // Three within the same hour, as a month is drawn, and one in a later.
            foreach (var (at, c) in new[] { ("2026-07-10T00:01Z", 15m), ("2026-07-10T00:06Z", 21m), ("2026-07-10T00:11Z", 21m), ("2026-07-10T04:00Z", 23m) })
                db.Add(new Feeding.Models.Environment.EnvironmentReading { RecordedAt = Rest.At(at).ToDateTime(), Channel = 1, SensorName = "Nursery", TemperatureCelsius = c });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Matches("Average 20.0 °C Lowest 15.0 °C Highest 23.0 °C", Browsing.Words(await browser.PageAsync("/feeding/charts/nursery?range=own&from=2026-07-01&to=2026-07-20")));
        // Drawn again every few minutes while it's about now, as a reading is no one's record.
        int Left(string page) => int.Parse(Regex.Match(page, "data-left=\"(\\d+)\"").Groups[1].Value);
        foreach (var range in (string[])["", "?range=7"]) Assert.InRange(Left(await browser.PageAsync("/feeding/charts/nursery" + range)), 1, 120);
        var today = Today().Item2;
        var chosen = Browsing.Words(await browser.PageAsync($"/feeding/charts/nursery?range=own&from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}"));
        Assert.DoesNotContain("The last 24 hours", chosen);
        Assert.Contains($"{today:dd/MM/yyyy}", chosen);
    }

    [Fact]
    public async Task Each_mark_is_at_its_own_clock_time_when_the_clocks_change()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            // 01:00 to 03:30 with 02:00 to 03:00 twice, and a feed at 03:30 on the day that has no 02:30.
            db.AddRange(new SleepSession { StartTime = Rest.At("2026-04-04T14:00Z").ToDateTime(), EndTime = Rest.At("2026-04-04T17:30Z").ToDateTime() },
                new FeedingEntry { DateTime = Rest.At("2026-10-03T16:30Z").ToDateTime(), IsBF = true });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var grid = await browser.PageAsync("/feeding/charts/sleep?view=grid&range=own&from=2026-04-04&to=2026-04-06");
        Assert.Equal(["Sun 5 Apr, 01:00 to 02:00: asleep 60m", "Sun 5 Apr, 02:00 to 03:00: asleep 60m", "Sun 5 Apr, 03:00 to 04:00: asleep 30m"], Regex.Matches(grid, "class=\"cell c1\" data-say=\"([^\"]*)\"").Select(m => m.Groups[1].Value));
        Assert.Matches("<td>05/04/2026</td>\\s*<td>3h 30m</td>", grid);
        var dot = Assert.Single(Dot.Matches(await browser.PageAsync("/feeding/charts/feeds?view=clock&range=own&from=2026-10-03&to=2026-10-05")));
        Assert.Equal(("14.58", "50"), (dot.Groups[3].Value, dot.Groups[4].Value));
    }

    [Fact]
    public async Task A_day_of_ones_own_has_its_hours_and_whats_left_out_is_said()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.AddRange(new FeedingEntry { DateTime = Rest.At("2026-07-10T02:00Z").ToDateTime(), IsIF = true, AmountFormula = "90" }, new SleepSession { StartTime = Rest.At("2026-07-09T12:00Z").ToDateTime(), EndTime = Rest.At("2026-07-09T16:00Z").ToDateTime() },
                new SleepSession { StartTime = Rest.At("2026-07-08T20:00Z").ToDateTime(), EndTime = Rest.At("2026-07-10T03:00Z").ToDateTime() });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        const string Day = "range=own&from=2026-07-10&to=2026-07-10";
        var each = await browser.PageAsync($"/feeding/charts/intake?view=each&{Day}");
        foreach (var hour in (string[])["06:00", "12:00", "18:00"]) Assert.Contains($"<b>{hour}</b>", each);
        Assert.Contains("1 sleep is down as longer than a day", Browsing.Words(await browser.PageAsync($"/feeding/charts/sleep?view=grid&{Day}")));
    }

    private static (TimeZoneInfo, DateOnly) Today()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
        return (zone, LocalTimes.DayOf(DateTime.UtcNow, zone));
    }

    [Theory]
    // Every hour of the night is as good as the next, so it's a stretch and not midnight.
    [InlineData("20-23 0-3", "Most often asleep from 20:00 to 04:00")]
    [InlineData("13", "Most often asleep from 13:00 to 14:00")]
    [InlineData("0-23", "No hour stands out")]
    [InlineData("", "No hour stands out")]
    public void The_hours_most_slept(string slept, string said)
    {
        var byHour = new double[24];
        foreach (var run in slept.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('-').Select(int.Parse).ToList()))
            for (var hour = run[0]; hour <= run[^1]; hour++) byHour[hour] = 0.9;
        Assert.Equal(said, ChartMaker.MostlyAsleep(byHour));
    }

    [Theory]
    [InlineData(new[] { 640d, 710 }, 0, 800, 200)]
    [InlineData(new[] { 3d }, 0, 3, 1)]
    [InlineData(new[] { 0d }, 0, 1, 1)]
    public void The_axis_takes_everything_in_and_ends_on_round_figures(double[] values, double from, double to, double step)
    {
        var plot = new Plot("", "", [""]) { Slots = [.. values.Select(v => new PlotSlot("", [v]))], Whole = true }.Scaled();
        Assert.Equal((from, to, step), (plot.From, plot.To, plot.Step));
    }

    [Fact]
    public void An_axis_that_neednt_start_at_nought_still_takes_in_the_lowest()
    {
        var plot = new Plot("", "", [""]) { Dots = [new(0, 36.4), new(1, 37.2)], Limits = [(38, "")] }.Scaled(fromNought: false, least: 38.5);
        Assert.True(plot.From <= 36.4 && plot.From > 35 && plot.To >= 38.5 && plot.Ticks.Count() is > 2 and < 8, $"{plot.From} to {plot.To} by {plot.Step}");
    }
}
