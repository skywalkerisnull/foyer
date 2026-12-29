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
        // To take off one figure, not all of them: an amount left empty is saved as not known.
        await formula.ClickAsync();
        await page.Keyboard.PressAsync("Backspace");
        await Expect(formula).ToHaveValueAsync("90");
        await page.Keyboard.PressAsync("Backspace");
        await Expect(formula).ToHaveValueAsync("9");
        await page.GetByLabel("Notes").First.ClickAsync();
        // All of them chosen on purpose are all taken off.
        await formula.ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+a");
        await page.Keyboard.PressAsync("Backspace");
        await Expect(formula).ToHaveValueAsync("");
        await formula.FillAsync("905");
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
        await weight.FillAsync("5.195");
        await Expect(page.Locator("#log .says:visible").First).ToHaveTextAsync("No change");
        await Expect(page.Locator("#log .says.lost")).ToHaveCountAsync(0);
        await weight.FillAsync("5.1");
        await Expect(page.Locator("#log .says.lost")).ToHaveTextAsync("100 g less than last time");
        await weight.FillAsync("");
        await Expect(page.Locator("#log form")).Not.ToContainTextAsync("than last time");
        // One at a time, and a temperature by itself.
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(1);
        await Press("Length").ClickAsync();
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(2);
        await Expect(Button(page, "Save")).ToBeInViewportAsync();
        // Never measured, so there's nothing to start from, and a press doesn't make one up.
        await Press("More: Length, cm").ClickAsync();
        await Expect(page.GetByLabel("Length, cm", new() { Exact = true })).ToHaveValueAsync("");
        await Expect(page.GetByLabel("Length, cm", new() { Exact = true })).ToBeFocusedAsync();
        // What's been typed isn't put away for it.
        await weight.FillAsync("5.3");
        await Press("Temperature").ClickAsync();
        await Expect(page.Locator("#log .measures-say")).ToHaveTextAsync("A temperature is recorded by itself. Save or clear the rest first.");
        await Expect(weight).ToHaveValueAsync("5.3");
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(2);
        // Nor by pressing its own name.
        await Press("Weight").ClickAsync();
        await Expect(page.Locator("#log .measures-say")).ToHaveTextAsync("Clear the figure first, or it wouldn't be recorded.");
        await Expect(weight).ToBeVisibleAsync();
        await weight.FillAsync("");
        await Press("Temperature").ClickAsync();
        await Expect(page.Locator("#log .measures-say")).ToHaveTextAsync("");
        await Expect(page.Locator("#log [data-measure]:visible")).ToHaveCountAsync(1);
        var heat = page.GetByLabel("Temperature, °C", new() { Exact = true });
        // As the chart draws it: a fever is 38 or more, and nothing under that is given a name.
        var says = page.Locator("#log form .field").Filter(new() { Has = heat }).Locator(".says");
        foreach (var (c, said) in new[] { ("38", "Fever. Under 3 months old, see a doctor straight away."), ("35.9", ""), ("37.9", ""), ("39.5", "Fever. Under 3 months old, see a doctor straight away.") })
        {
            await heat.FillAsync(c);
            await Expect(says).ToHaveTextAsync(said);
        }

        await page.Locator("dialog.fd-sheet").EvaluateAsync("d => d.scrollTop = 0");
        await visit.LooksRightAsync($"quick-measure-{width}");
    }

    /// <summary>24 hours once read as 2, and 5 typed on 60 mL made 605. So every box for a figure shows all of the longest it takes, and a tap and a figure put that one in its place.</summary>
    [Theory, InlineData(360), InlineData(390), InlineData(1280)]
    public async Task Every_figure_shows_whole_and_is_replaced_by_the_next(int width)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        var food = await api.FoodAsync("Pear");
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.65, Time = Rest.Ago(30) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, false);
        var page = visit.Page;
        SortedSet<string> tried = [];
        foreach (var path in new[] { "log/feed", "log/measurement", $"medicines/{medicine.Id}", "medicines/new", "formula", "baby", "foods/new", $"foods/{food.Id}", "foods" })
        {
            await page.GotoAsync(app.Address + "feeding/" + path);
            await page.EvaluateAsync("() => { for (const d of document.querySelectorAll('#main details')) d.open = true; for (const t of document.querySelectorAll('#main [name=breast], #main [name=ebm], #main [name=formula]')) if (!t.checked) t.click(); }");
            foreach (var way in path switch { "formula" => ["Feeds a day", "Hours between feeds"], "log/measurement" => ["", "Length", "Head", "Temperature"], _ => new[] { "" } })
            {
                if (path == "log/measurement" && way.Length > 0)
                {
                    foreach (var typed in await page.Locator("#main [data-measure]:visible input[inputmode=decimal]").AllAsync()) await typed.FillAsync("");
                    await page.GetByRole(AriaRole.Button, new() { Name = way, Exact = true }).ClickAsync();
                }
                else if (way.Length > 0) await page.GetByRole(AriaRole.Radio, new() { Name = way }).CheckAsync(new() { Force = true });
                foreach (var box in await page.Locator("#main input:is([inputmode=numeric], [inputmode=decimal], [data-step])").AllAsync())
                {
                    if (!await box.IsVisibleAsync()) continue;
                    var name = await box.GetAttributeAsync("name");
                    var most = await box.GetAttributeAsync("maxlength") is { } said ? int.Parse(said, System.Globalization.CultureInfo.InvariantCulture) : 6;
                    var longest = await box.GetAttributeAsync("inputmode") == "decimal" ? "28.885"[..Math.Min(most, 6)] : "8888"[..Math.Min(most, 4)];
                    await box.FillAsync(longest);
                    await visit.LooksRightAsync($"figure-{name}-{width}");
                    await page.EvaluateAsync("() => document.activeElement.blur()");
                    await box.ClickAsync();
                    await page.Keyboard.TypeAsync("7");
                    Assert.True(await box.InputValueAsync() == "7", $"{path}, {name}: 7 on {longest} made {await box.InputValueAsync()}.");
                    tried.Add(name!);
                }
            }
        }

        Assert.Empty(new HashSet<string>(["breast_minutes", "ebm_ml", "formula_ml", "weight_kg", "temperature_c", "length_cm", "head_cm", "interval_hours", "max_doses", "period_hours", "age_months", "feeds_per_day", "hours_between_feeds",
            "birth_weight_g", "birth_length_cm", "every_days"]).Except(tried));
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
        // With no time there's nothing to move, and the day chosen isn't today's.
        await page.Locator("[name=date]").FillAsync($"{Home().AddDays(-3):yyyy-MM-dd}");
        await page.Locator("[name=time]").FillAsync("");
        await Expect(page.Locator("main").GetByRole(AriaRole.Button, new() { Name = "5 minutes earlier", Exact = true })).ToBeDisabledAsync();
        await page.Locator("[name=time]").FillAsync("09:30");
        await PressAsync("5 minutes earlier");
        Assert.Equal(Home().AddDays(-3).Date.AddHours(9).AddMinutes(25), await SaysAsync());
    }
}
