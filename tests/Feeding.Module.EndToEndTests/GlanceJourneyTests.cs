using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class GlanceJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private const string Look = "() => document.dispatchEvent(new Event('visibilitychange'))";

    /// <summary>What a medicine's count rests on is asked again with whether it may be given, and goes when that can't be asked.</summary>
    [Theory, InlineData(390, true), InlineData(1280, false)]
    public async Task A_medicines_figures_are_never_old_ones(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true })).Id;
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(6) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/medicines");
        await visit.ListeningAsync();
        var state = page.Locator("[data-medicine]");
        await Expect(state).ToContainTextAsync("May be given now");
        await Expect(state).ToContainTextAsync("1 of 4 in 24h");
        await page.GetByText("Rules and doses").ClickAsync();
        await visit.LooksRightAsync($"glance-medicines-{width}");
        await page.GetByRole(AriaRole.Link, new() { Name = "Give Panadol" }).ClickAsync();
        await Button(page.Locator("#log"), "Save").ClickAsync();
        await Expect(page.Locator("#medicines [data-medicine]")).ToContainTextAsync("Wait until");
        await Expect(page.Locator("#medicines .dosed")).ToContainTextAsync("2 of 4 in 24h, next in");
        // Still open after it was redrawn.
        await Expect(page.Locator($"#given-{id}")).ToHaveAttributeAsync("open", "");
        visit.Failing = "/feeding/medicines/states";
        await page.RouteAsync("**/feeding/medicines/states?*", r => r.AbortAsync());
        await page.EvaluateAsync(Look);
        await Expect(page.Locator("#medicines [data-medicine]")).ToContainTextAsync("As of ");
        await Expect(page.Locator("#medicines .dosed")).ToHaveCountAsync(0);
        // Nor does Give look as if it may be pressed.
        // Both at once, as the list may be redrawn between one and the other.
        var colours = await page.EvaluateAsync<string[]>("() => ['.stop', '.give'].map(c => getComputedStyle(document.querySelector('#medicines ' + c)).backgroundColor)");
        Assert.NotEqual("", colours[0]);
        Assert.Equal(colours[0], colours[1]);
        await page.UnrouteAsync("**/feeding/medicines/states?*");
        await page.EvaluateAsync(Look);
        await Expect(page.Locator("#medicines .dosed")).ToContainTextAsync("2 of 4 in 24h");
    }

    /// <summary>One press, in the row itself, and every row stays where it was.</summary>
    [Theory, MemberData(nameof(Ways))]
    public async Task A_medicine_is_stopped_in_one_press(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        foreach (var name in (string[])["Aspirin", "Infacol", "Nurofen", "Panadol"]) await api.PostAsync<Medicine>("medicines", new Medicine { Name = name, IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/medicines");
        if (script) await visit.ListeningAsync();
        await visit.LooksRightAsync(Named("medicines-stop", script, width));
        var stop = page.GetByRole(AriaRole.Button, new() { Name = "Stop giving Infacol" });
        await stop.ScrollIntoViewIfNeededAsync();
        // In one go: the list may be redrawn between finding a row and measuring it.
        Task<double> TopAsync(string name) => page.EvaluateAsync<double>("name => [...document.querySelectorAll('#live-medicines a.over-row')].find(a => a.textContent === name).getBoundingClientRect().top", name);
        var (before, below) = (await TopAsync("Infacol"), await TopAsync("Nurofen"));
        await stop.ClickAsync();
        var again = page.GetByRole(AriaRole.Button, new() { Name = "Start again giving Infacol" });
        await Expect(again).ToBeVisibleAsync();
        await Expect(page.Locator("#live-count")).ToContainTextAsync("3 being given, of 4");
        Assert.Equal(["Aspirin", "Infacol", "Nurofen", "Panadol"], await page.Locator("#live-medicines a.over-row").AllTextContentsAsync());
        if (script)
        {
            await Expect(page.Locator("#said")).ToContainTextAsync("Infacol: no longer given");
            // Neither it nor the ones after it move.
            Assert.Equal(before, await TopAsync("Infacol"), 1.0);
            Assert.Equal(below, await TopAsync("Nurofen"), 1.0);
            await Expect(again).ToBeFocusedAsync();
        }

        await visit.LooksRightAsync(Named("medicines-stopped", script, width));
        await again.ClickAsync();
        await Expect(stop).ToBeVisibleAsync();
        await Expect(page.Locator("#live-count")).ToContainTextAsync("4 being given, of 4");
        if (!script) return;
        // One added by someone else while it's open has a button that works too.
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Zyrtec", IntervalHours = 24, Active = true });
        await page.GetByRole(AriaRole.Button, new() { Name = "Stop giving Zyrtec" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Start again giving Zyrtec" })).ToBeVisibleAsync();
        Assert.False((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Single(m => m.Name == "Zyrtec").Active);
        // The other button comes where this one was: the second tap of two isn't meant for it.
        await page.EvaluateAsync("""
            () => new Promise(done => {
              const find = name => [...document.querySelectorAll('#live-medicines button.stop')].find(b => b.textContent === name);
              const look = new MutationObserver(() => { const again = find('Start again giving Infacol'); if (again) { look.disconnect(); again.click(); done(); } });
              look.observe(document.getElementById('today') ?? document.body, { childList: true, subtree: true });
              find('Stop giving Infacol').click();
            })
            """);
        await page.WaitForTimeoutAsync(1500);
        Assert.False((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Single(m => m.Name == "Infacol").Active);
        await again.ClickAsync();
        await Expect(stop).ToBeVisibleAsync();
    }

    [Theory, InlineData(390, false), InlineData(1280, true)]
    public async Task The_formula_guide_follows_each_press(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6, Time = Rest.Ago(24 * 20) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        ILocator Press(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await page.GotoAsync(app.Address + "feeding/formula");
        var guide = page.Locator("#guide");
        // Under a month: 150 mL/kg over seven feeds.
        await Expect(guide).ToContainTextAsync("About 130 mL a feed");
        await Press("More: Weight, kg").ClickAsync();
        await Expect(page.GetByLabel("Weight, kg", new() { Exact = true })).ToHaveValueAsync("6.0");
        await Press("More: Weight, kg").ClickAsync();
        await page.GetByLabel("Age, months", new() { Exact = true }).FillAsync("4");
        await page.GetByLabel("Age, months", new() { Exact = true }).BlurAsync();
        await Expect(guide).ToContainTextAsync("732 mL a day");
        await Expect(page.Locator("#by-age .now-row")).ToContainTextAsync("3 to 6 months");
        await page.GetByLabel("Weight, kg", new() { Exact = true }).FillAsync("99");
        await page.GetByLabel("Weight, kg", new() { Exact = true }).BlurAsync();
        await Expect(page.Locator("#weight_kg-error")).ToContainTextAsync("Use 0.3 to 40 kg");

        await page.GetByRole(AriaRole.Radio, new() { Name = "Hours between feeds" }).CheckAsync();
        await Expect(page.GetByLabel("Feeds a day", new() { Exact = true }).And(page.Locator(".box"))).ToBeHiddenAsync();
        await Press("More: Hours between feeds").ClickAsync();
        var slide = page.GetByRole(AriaRole.Slider, new() { Name = "More or less than the guide, %" });
        var tried = page.Locator("#tried");
        // The last weight typed was wrong, so it's the baby's own again.
        await page.GetByLabel("Weight, kg", new() { Exact = true }).FillAsync("");
        await page.GetByLabel("Age, months", new() { Exact = true }).FillAsync("");
        await page.GetByLabel("Age, months", new() { Exact = true }).BlurAsync();
        // Six feeds, and by the keyboard 5% less. 900 mL, then 855.
        await Expect(tried).ToContainTextAsync("About 150 mL a feed");
        await slide.FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await Expect(slide).ToHaveValueAsync("-5");
        await Expect(slide).ToHaveAttributeAsync("aria-valuetext", "5% less than the guide");
        await Expect(page.Locator(".slides output")).ToHaveTextAsync("\u22125%");
        await Expect(tried).ToContainTextAsync("About 145 mL a feed");
        await Expect(tried).ToContainTextAsync("Not saved yet. With what's saved it's 130 mL.");
        await Expect(guide).ToContainTextAsync("About 145 mL a feed");
        await Expect(slide).ToBeFocusedAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "10 mL" }).CheckAsync();
        await Expect(tried).ToContainTextAsync("About 140 mL a feed");
        await Expect(tried).ToBeInViewportAsync();
        await visit.LooksRightAsync($"glance-formula-{width}");
        // Nothing's kept until it's saved, for anyone.
        Assert.Equal((0, 5), (await api.GetAsync<FormulaGuide>("formula-guide")).Settings is var kept ? (kept.AdjustmentPercent, kept.RoundToMl) : default);
        await Button(page, "Save").ClickAsync();
        await Expect(tried).ToContainTextAsync("As saved");
        await Expect(guide).ToContainTextAsync("one every 4 hours");
        await Expect(guide).ToContainTextAsync("-5%");
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task More_and_what_it_leads_to(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var drops = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(30), EndTime = Rest.Ago(29) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/more");
        await Expect(page.Locator("#live-more")).ToContainTextAsync("Not given yet today");
        await visit.LooksRightAsync(Named("glance-more", script, width));
        if (script)
        {
            await visit.ListeningAsync();
            await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id });
            await Expect(page.Locator("#live-more")).ToContainTextAsync("Given today");
        }

        await page.Locator("#main").GetByRole(AriaRole.Link, new() { Name = "Sleep", Exact = true }).ClickAsync();
        await Expect(page.Locator("#sleep .slept")).ToHaveCountAsync(1);
        await visit.LooksRightAsync(Named("glance-sleep", script, width));
        await page.Locator(".slept a").First.ClickAsync();
        await Button(page, "Delete").ClickAsync();
        await Expect(page.Locator("#sleep .done")).ToContainTextAsync("Sleep deleted");
        await visit.LooksRightAsync(Named("glance-deleted", script, width));
        await Button(page, "Undo").ClickAsync();
        await Expect(page.Locator(".slept")).ToHaveCountAsync(1);
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.6) });
        await page.GotoAsync(app.Address + "feeding/sleep");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Now awake, end the" })).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("glance-asleep", script, width));
        await page.GotoAsync(app.Address + "feeding/observations");
        await visit.LooksRightAsync(Named("glance-observations", script, width));
        await page.GotoAsync(app.Address + "feeding/medicines/" + drops.Id);
        await visit.LooksRightAsync(Named("glance-medicine", script, width));
        await Button(page, "Stop giving it").ClickAsync();
        await Expect(page.Locator("#live-count")).ToContainTextAsync("0 being given, of 1");
        await page.GetByRole(AriaRole.Button, new() { Name = "Start again giving Vitamin D" }).ClickAsync();
        await Expect(page.Locator("#live-count")).ToContainTextAsync("1 being given, of 1");
        await page.GotoAsync(app.Address + "feeding/vitamin-d");
        await visit.LooksRightAsync(Named("glance-vitamin-d", script, width));
        await page.Locator("#main").GetByRole(AriaRole.Link, new() { Name = "Give Vitamin D" }).ClickAsync();
        await Expect(page.Locator("#main [data-medicine]")).ToBeVisibleAsync();
    }

    /// <summary>Short: the day in one row of figures on a phone, and the allergens as wide as their names, several to a row.</summary>
    [Theory, MemberData(nameof(Ways))]
    public async Task Today_is_short_with_a_day_of_records(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        foreach (var name in (string[])["Almond", "Barley", "Brazil Nut", "Cashew", "Cheese", "Cow's Milk", "Egg", "Fish", "Hazelnut", "Mustard Seeds", "Oats", "Peanuts", "Pistachio", "Shellfish", "Walnut"]) await api.FoodAsync(name, allergen: true);
        foreach (var (name, ago) in ((string, double)[])[("Panadol", 6), ("Testofen", 1)])
        {
            var id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = name, IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true })).Id;
            await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(ago) });
        }

        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, BreastMinutes = 18, Time = Rest.Ago(0.01) });
        await api.PostAsync<Feed>("feeds", new Feed { Ebm = true, EbmMl = 90, Time = Rest.Ago(0.02) });
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120, Time = Rest.Ago(26) });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Medium, Dirty = NappySize.Small, Time = Rest.Ago(0.03) });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(10), EndTime = Rest.Ago(0.5) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        var sums = await page.Locator("#live-now > section").First.BoundingBoxAsync();
        Assert.InRange(sums!.Height, 40, width == 390 ? 185 : 270);
        if (width == 390) Assert.InRange(await page.EvaluateAsync<int>("() => new Set([...document.querySelectorAll('.al')].map(e => Math.round(e.getBoundingClientRect().top))).size"), 2, 7);
        // On a phone the day's last: what's due, and what may be given, come first. Beside it on anything wider.
        async Task<float> TopAsync(string heading) => (await page.GetByRole(AriaRole.Heading, new() { Name = heading, Exact = true }).BoundingBoxAsync())!.Y;
        float[] tops = [await TopAsync("So far today"), await TopAsync("Allergens"), await TopAsync("Solids"), await TopAsync("Medicines")];
        Assert.Equal(tops.Order(), tops);
        var recent = await TopAsync("Recent activity");
        if (width == 390) Assert.True(recent > tops[^1]); else Assert.InRange(recent, tops[0] - 4, tops[0] + 4);
        await visit.LooksRightAsync(Named("today-full", script, width));
        await page.Locator("#live-day").ScrollIntoViewIfNeededAsync();
        await visit.LooksRightAsync(Named("today-latest", script, width));
    }

    /// <summary>How long until it may be given counts down by itself, and never says it may be: the server does.</summary>
    [Fact]
    public async Task How_long_yet_counts_down()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true })).Id;
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = id, Time = Rest.Ago(1) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, true);
        var page = visit.Page;
        await page.Clock.InstallAsync();
        // Asked as it begins to listen, the server's own answer would put back what's changed below.
        var first = page.WaitForResponseAsync("**/feeding/medicines/states?*");
        await page.GotoAsync(app.Address + "feeding/today");
        await visit.ListeningAsync();
        await (await first).FinishedAsync();
        await page.EvaluateAsync("() => new Promise(done => setTimeout(done, 200))");
        var left = page.Locator("#today time[data-until]");
        await Expect(left).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^(3h|2h 59m)$"));
        await page.RouteAsync("**/feeding/medicines/states?*", r => r.FulfillAsync(new() { Status = 204 }));
        await page.EvaluateAsync("() => { const t = document.querySelector('#today time[data-until]'); t.dateTime = new Date(Date.parse(t.dateTime) - 175 * 60000).toISOString(); }");
        await page.Clock.RunForAsync(20_000);
        await Expect(left).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^[45]m$"));
        Assert.Contains("Wait until", await page.Locator("#today [data-medicine]").InnerTextAsync());
    }

    /// <summary>A sleep under way is longer each minute, though nobody records anything.</summary>
    [Fact]
    public async Task Sleep_so_far_grows_on_an_open_page()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.5) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.Clock.InstallAsync();
        foreach (var (path, part) in ((string, string)[])[("more", "#live-more"), ("sleep", "#live-sums")])
        {
            await SetAsync(30);
            await page.GotoAsync(app.Address + "feeding/" + path);
            await visit.ListeningAsync();
            await Expect(page.Locator(part)).ToContainTextAsync(new System.Text.RegularExpressions.Regex("3[01]m"));
            // As if the time had passed: nothing is told of it.
            await SetAsync(150);
            await page.Clock.RunForAsync(95_000);
            await Expect(page.Locator(part)).ToContainTextAsync(new System.Text.RegularExpressions.Regex("2h 3[01]m"));
        }

        async Task SetAsync(int minutes)
        {
            await using var data = Npgsql.NpgsqlDataSource.Create(app.Tables);
            await using var began = data.CreateCommand($"UPDATE \"SleepSessions\" SET \"StartTime\" = now() - interval '{minutes} minutes'");
            await began.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }
}
