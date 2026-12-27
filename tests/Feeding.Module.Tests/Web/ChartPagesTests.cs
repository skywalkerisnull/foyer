using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Web;
using Feeding.Services.Ui;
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
        var words = Browsing.Words(await browser.PageAsync("/feeding/charts/medicines"));
        Assert.Contains("More than allowed on 1 day", words);
        Assert.Contains("2 allowed", words);
        Assert.Contains("3 in 24h of 2", words);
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
        var plot = new Plot("", "", [""]) { Dots = [new(0, 36.4), new(1, 37.2)], Limit = (38, "") }.Scaled(fromNought: false, least: 38.5);
        Assert.True(plot.From <= 36.4 && plot.From > 35 && plot.To >= 38.5 && plot.Ticks.Count() is > 2 and < 8, $"{plot.From} to {plot.To} by {plot.Step}");
    }
}
