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
        await page.GetByText("Given lately").ClickAsync();
        await visit.LooksRightAsync($"glance-medicines-{width}");
        await page.GetByRole(AriaRole.Link, new() { Name = "Give Panadol" }).ClickAsync();
        await page.Locator("#log").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#medicines [data-medicine]")).ToContainTextAsync("Wait until");
        await Expect(page.Locator("#medicines .dosed")).ToContainTextAsync("2 of 4 in 24h, next in");
        // Still open after it was redrawn.
        await Expect(page.Locator($"#given-{id}")).ToHaveAttributeAsync("open", "");
        visit.Failing = "/feeding/medicines/states";
        await page.RouteAsync("**/feeding/medicines/states", r => r.AbortAsync());
        await page.EvaluateAsync(Look);
        await Expect(page.Locator("#medicines [data-medicine]")).ToContainTextAsync("As of ");
        await Expect(page.Locator("#medicines .dosed")).ToHaveCountAsync(0);
        await page.UnrouteAsync("**/feeding/medicines/states");
        await page.EvaluateAsync(Look);
        await Expect(page.Locator("#medicines .dosed")).ToContainTextAsync("2 of 4 in 24h");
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
        await Press("Less: More or less than the guide, %").ClickAsync();
        await Expect(page.Locator("#adjustment_percent")).ToHaveValueAsync("-5");
        await visit.LooksRightAsync($"glance-formula-{width}");
        await Button(page, "Save").ClickAsync();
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
        await page.GotoAsync(app.Address + "feeding/vitamin-d");
        await visit.LooksRightAsync(Named("glance-vitamin-d", script, width));
        await page.Locator("#main").GetByRole(AriaRole.Link, new() { Name = "Give Vitamin D" }).ClickAsync();
        await Expect(page.Locator("#main [data-medicine]")).ToBeVisibleAsync();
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
