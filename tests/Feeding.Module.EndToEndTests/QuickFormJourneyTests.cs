using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class QuickFormJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, InlineData(390, true), InlineData(1280, false)]
    public async Task Amounts_go_up_and_down_by_a_press(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 5.2, Time = Rest.Ago(30) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        ILocator Press(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

        await OpenAsync(page, "Feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await Press("More: Formula, mL").ClickAsync();
        await Press("More: Formula, mL").ClickAsync();
        await Press("Less: Formula, mL").ClickAsync();
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync("120");
        var (less, box) = (await Press("Less: Formula, mL").BoundingBoxAsync(), await page.GetByLabel("Formula, mL", new() { Exact = true }).BoundingBoxAsync());
        Assert.True(less!.X + less.Width <= box!.X && Math.Abs(less.Y - box.Y) < 8, "The presses aren't beside the box.");
        await visit.LooksRightAsync($"quick-feed-{width}");
        // A tap on the figure is to put another in its place: typed after it, 5 would be 1205. A second tap is to change part of it.
        var formula = page.GetByLabel("Formula, mL", new() { Exact = true });
        await formula.ClickAsync();
        await page.Keyboard.TypeAsync("90");
        await Expect(formula).ToHaveValueAsync("90");
        await formula.ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.TypeAsync("5");
        await Expect(formula).ToHaveValueAsync("905");
        await page.GetByLabel("Notes").First.ClickAsync();
        await formula.ClickAsync();
        await page.Keyboard.TypeAsync("120");
        await Expect(formula).ToHaveValueAsync("120");
        await Expect(page.Locator("#log legend").First).ToHaveTextAsync("What · 2 selected");
        await Button(page, "Save combo feed").ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("120 mL");

        await OpenAsync(page, "Measure");
        var weight = page.GetByLabel("Weight, kg", new() { Exact = true });
        // Starts from what it was, and only once it's touched: what wasn't measured isn't recorded.
        await Expect(weight).ToHaveValueAsync("");
        await Press("More: Weight, kg").ClickAsync();
        await Expect(weight).ToHaveValueAsync("5.20");
        await Press("More: Weight, kg").ClickAsync();
        await Expect(weight).ToHaveValueAsync("5.25");
        await Expect(page.Locator("#log form")).ToContainTextAsync("50 g more than last time");
        await weight.FillAsync("");
        await Expect(page.Locator("#log form")).Not.ToContainTextAsync("than last time");
        // One at a time, and a temperature by itself.
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(1);
        await Press("Length").ClickAsync();
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(2);
        await Expect(Button(page, "Save")).ToBeInViewportAsync();
        await Press("Temperature").ClickAsync();
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(1);
        var heat = page.GetByLabel("Temperature, °C", new() { Exact = true });
        foreach (var (c, band) in new[] { ("35.9", "Below normal"), ("37.5", "Normal"), ("37.6", "Mild fever"), ("38.6", "High fever") })
        {
            await heat.FillAsync(c);
            await Expect(page.Locator("#log form")).ToContainTextAsync(band);
        }

        await page.Locator("dialog.fd-sheet").EvaluateAsync("d => d.scrollTop = 0");
        await visit.LooksRightAsync($"quick-measure-{width}");
    }

    [Fact]
    public async Task A_breastfeed_counts_until_its_ended()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(12.2 / 60) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, true);
        var page = visit.Page;
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("Still feeding") }).ClickAsync();
        await Expect(page.Locator(".going .count")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^1[23]:\\d\\d$"));
        await visit.LooksRightAsync("quick-going-390");
        var (card, count) = (await page.Locator(".going").BoundingBoxAsync(), await page.Locator(".going .count").BoundingBoxAsync());
        Assert.InRange(count!.X + count.Width / 2 - card!.X - card.Width / 2, -2, 2);
        // Typed minutes are what's saved by Enter: it isn't ended behind their back.
        await page.GetByLabel("Minutes at the breast", new() { Exact = true }).FillAsync("9");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#said")).ToContainTextAsync("Saved");
        Assert.Equal(9, (await api.GetAsync<Feed>($"feeds/{feed.Id}")).BreastMinutes);
    }

    /// <summary>The page's clock is where home is, and the phone is somewhere else.</summary>
    [Fact]
    public async Task The_time_is_set_with_a_thumb()
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Home:TimeZone=Asia/Tokyo");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/nappy");
        DateTime Home() => DateTime.UtcNow.AddHours(9);
        async Task<DateTime> SaysAsync() => DateTime.Parse($"{await page.Locator("[name=date]").InputValueAsync()}T{await page.Locator("[name=time]").InputValueAsync()}", System.Globalization.CultureInfo.InvariantCulture);
        Task PressAsync(string name) => page.Locator("main").GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();
        await PressAsync("15 minutes earlier");
        await PressAsync("5 minutes earlier");
        Assert.InRange((Home() - await SaysAsync()).TotalMinutes, 19, 22);
        await PressAsync("5 minutes later");
        Assert.InRange((Home() - await SaysAsync()).TotalMinutes, 14, 17);
        // Over midnight the day goes too, and never past now.
        await page.Locator("[name=time]").FillAsync("00:03");
        var day = (await SaysAsync()).Date;
        await PressAsync("5 minutes earlier");
        Assert.Equal(day.AddMinutes(-2), await SaysAsync());
        await PressAsync("Now");
        await PressAsync("15 minutes later");
        Assert.InRange((Home() - await SaysAsync()).TotalMinutes, 0, 2);
        await visit.LooksRightAsync("quick-time-390");
    }
}
