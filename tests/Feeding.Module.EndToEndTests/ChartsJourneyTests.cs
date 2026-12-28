using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Environment;
using Feeding.Models.Solids;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Feeding.Services.Ui;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class ChartsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Every_chart(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Ecowitt:NurseryChannel=1");
        await FillAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await ToChartsAsync(page, width);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Charts", Level = 1 })).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("charts", script, width));
        await page.Locator("#main").GetByRole(AriaRole.Link, new() { Name = "Milk by bottle" }).ClickAsync();
        await Expect(page.Locator(".hero")).ToContainTextAsync("mL a day");
        await visit.LooksRightAsync(Named("chart-intake", script, width));
        if (script)
        {
            // Under a finger, then by the arrow keys.
            var plot = page.Locator(".plot").First;
            await plot.Locator(".area").EvaluateAsync("e => e.scrollIntoView({ block: 'center', behavior: 'instant' })");
            var box = (await plot.Locator(".slot").Nth(2).BoundingBoxAsync())!;
            await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + 20);
            var said = await plot.Locator(".slot").Nth(2).GetAttributeAsync("data-say");
            await Expect(plot.Locator(".readout")).ToHaveTextAsync(said!);
            await plot.Locator(".area").PressAsync("ArrowRight");
            await Expect(plot.Locator(".readout")).ToHaveTextAsync((await plot.Locator(".slot").Nth(3).GetAttributeAsync("data-say"))!);
            // Someone else's feed redraws it, and the keys carry on from there.
            using var api = await app.ApiAsync();
            var today = await plot.Locator(".slot").Last.GetAttributeAsync("data-say");
            await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 77 });
            await Expect(plot.Locator(".slot").Last).Not.ToHaveAttributeAsync("data-say", today!);
            await Expect(plot.Locator(".area")).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("ArrowRight");
            await Expect(plot.Locator(".readout")).ToHaveTextAsync((await plot.Locator(".slot").Nth(4).GetAttributeAsync("data-say"))!);
        }

        await page.GetByText("The figures").ClickAsync();
        await Expect(page.Locator(".figures td").First).ToBeVisibleAsync();

        foreach (var at in (string[])["intake?range=30", "intake?range=year", "intake?view=side", "intake?view=each", "feeds", "feeds?view=clock", "feeds?view=clock&range=90", "feeds?view=gap", "feeds?view=gaps", "breastfeeding", "breastfeeding?view=each", "sleep", "sleep?view=grid", "sleep?view=grid&range=30", "sleep?range=90", "sleep?view=hours", "nappies", "medicines", "temperature?range=30", "growth", "solids?range=90", "nursery", "nursery?range=7"])
        {
            await page.GotoAsync($"{app.Address}feeding/charts/{at}");
            await Expect(page.Locator(".area").First).ToBeVisibleAsync();
            await visit.LooksRightAsync(Named("chart-" + at.Replace("?", "-", StringComparison.Ordinal).Replace("=", "-", StringComparison.Ordinal).Replace("&", "-", StringComparison.Ordinal), script, width));
        }
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Turning_a_kind_off_and_choosing_the_dates(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await FillAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync($"{app.Address}feeding/charts/feeds");
        var expressed = page.Locator("#show-ebm");
        await Expect(page.Locator(".heap .c2").First).ToBeVisibleAsync();
        // As far down as it goes with the chip still in sight.
        var down = script ? await page.EvaluateAsync<double>("() => { const m = document.getElementById('main'); m.scrollTop = 60; return m.scrollTop; }") : 0;
        await expressed.ClickAsync();
        await Expect(page.Locator(".heap .c2")).ToHaveCountAsync(0);
        await Expect(page.Locator(".heap .c3").First).ToBeVisibleAsync();
        await Expect(expressed).ToHaveAccessibleNameAsync("Expressed is hidden: show it");
        if (script)
        {
            await Expect(expressed).ToBeFocusedAsync();
            Assert.Equal(down, await page.EvaluateAsync<double>("() => document.getElementById('main').scrollTop"));
        }

        await visit.LooksRightAsync(Named("chart-feeds-off", script, width));
        // Another view keeps it off, and so do other dates.
        await page.GetByRole(AriaRole.Link, new() { Name = "Clock", Exact = true }).ClickAsync();
        await Expect(page.Locator(".area.rows .dot").First).ToBeVisibleAsync();
        await Expect(page.Locator(".dot.c2")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Dates", Exact = true }).ClickAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await page.GetByLabel("From", new() { Exact = true }).FillAsync($"{today.AddDays(-14):yyyy-MM-dd}");
        await page.GetByLabel("To", new() { Exact = true }).FillAsync($"{today.AddDays(-3):yyyy-MM-dd}");
        await visit.LooksRightAsync(Named("chart-dates", script, width));
        await Button(page, "Show").ClickAsync();
        await Expect(page.Locator("#live-chart")).ToContainTextAsync($"{today.AddDays(-14):dd/MM/yyyy} to {today.AddDays(-3):dd/MM/yyyy}");
        await Expect(page.Locator(".dot.c2")).ToHaveCountAsync(0);
        await expressed.ClickAsync();
        await Expect(page.Locator(".dot.c2").First).ToBeVisibleAsync();
        if (!script) return;
        // Not while the page is still changing into this one: nothing hears the mouse then.
        await visit.LooksRightAsync(Named("chart-clock-dates", script, width));
        // On the clock the nearest is the nearest both ways: what's pointed at is what's said.
        var dot = page.Locator(".rows .dot.c3").First;
        await dot.EvaluateAsync("e => e.scrollIntoView({ block: 'center', behavior: 'instant' })");
        var box = (await dot.BoundingBoxAsync())!;
        var says = (await dot.GetAttributeAsync("data-say"))!;
        // A hand keeps moving, and one move made as the page is still changing is never heard.
        for (var i = 0; i < 20 && await page.Locator(".readout").TextContentAsync() != says; i++)
        {
            await page.Mouse.MoveAsync(box.X + box.Width / 2 + i % 2, box.Y + box.Height / 2);
            await page.WaitForTimeoutAsync(50);
        }

        await Expect(page.Locator(".readout")).ToHaveTextAsync(says);
    }

    private static async Task FillAsync(FeedingApp app)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BabyProfileService>().SaveAsync(new() { DateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-240)), Sex = "female" });
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        foreach (var hours in (double[])[20, 26, 31, 36, 41, 90]) await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(hours) });
        foreach (var (days, kg, cm, head) in new[] { (238, 3.3, 49.5, 34.1), (200, 4.6, 54.5, 37.0), (150, 6.1, 60.5, 39.8), (90, 7.2, 65.1, 41.9), (20, 8.0, 69.0, 43.4) })
            await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = kg, LengthCm = cm, HeadCm = head, Time = Rest.Ago(24 * days) });
        foreach (var (hours, c) in new[] { (300, 36.7), (200, 37.4), (192, 38.4), (180, 38.1), (150, 36.9) }) await api.PostAsync<Measurement>("measurements", new Measurement { TemperatureC = c, Time = Rest.Ago(hours) });

        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync();
        var now = DateTime.UtcNow;
        for (var day = 0; day < 200; day++)
        {
            // Every so often a day nobody wrote down.
            if (day % 17 == 9) continue;
            for (var n = 0; n < 6 + day % 3; n++)
            {
                var kind = (n + day) % 3;
                db.FeedingEntries.Add(new() { DateTime = now.AddDays(-day).AddHours(-0.5 - 3 * n), IsBF = kind == 0, BFDurationMinutes = kind == 0 ? 10 + (day * 7 + n) % 15 : null, IsEBM = kind == 1, AmountEBM = kind == 1 ? $"{60 + day % 40}" : null, IsIF = kind == 2, AmountFormula = kind == 2 ? $"{90 + n * 10}" : null });
                if (n < 4 + day % 4) db.FeedingEntries.Add(new() { DateTime = now.AddDays(-day).AddHours(-1 - 3 * n), WetNappies = Feeding.Models.NappiesType.M, DirtyNappies = n % 3 == 0 ? Feeding.Models.NappiesType.S : null });
            }

            db.SleepSessions.Add(new() { StartTime = now.Date.AddDays(-day).AddHours(-15), EndTime = now.Date.AddDays(-day).AddHours(-6 + day % 3) });
            db.SleepSessions.Add(new() { StartTime = now.Date.AddDays(-day).AddHours(-22), EndTime = now.Date.AddDays(-day).AddHours(-20.5) });
        }

        var allergen = await db.FoodClassifications.FirstOrDefaultAsync(c => c.Name == "Allergen") ?? new() { Name = "Allergen" };
        var foods = Enumerable.Range(0, 8).Select(n => new SolidFood { Name = $"Journey food {n}", Classifications = n < 2 ? [allergen] : [] }).ToList();
        for (var day = 0; day < 60; day++) db.SolidFoodLogs.Add(new() { Food = foods[(day + day / 7) % 8], LogDate = DateOnly.FromDateTime(now.AddDays(-day)) });
        db.FoodReactions.Add(new() { ReactionDate = DateOnly.FromDateTime(now.AddDays(-15)), Description = "Rash" });
        for (var n = 0; n < 24 * 8; n++) if (n is < 60 or > 80) db.EnvironmentReadings.Add(new EnvironmentReading { RecordedAt = now.AddHours(-n), Channel = 1, SensorName = "Nursery", TemperatureCelsius = 20 + (decimal)Math.Round(2 * Math.Sin(n / 4d), 1) });
        await db.SaveChangesAsync();
    }
}
