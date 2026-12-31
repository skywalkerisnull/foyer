using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using Npgsql;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>Two parents, two phones.</summary>
public class LiveJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static readonly LocatorAssertionsToContainTextOptions Soon = new() { Timeout = 3_000 };

    [Fact]
    public async Task What_one_logs_the_other_sees()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var one = await Visit.StartAsync(Browsers, app, true, 390, false);
        await using var two = await Visit.StartAsync(Browsers, app, true, 1280, false);
        await using var three = await Visit.StartAsync(Browsers, app, true, 390, true);
        await three.Page.GotoAsync(app.Address + "feeding/timeline?view=list");
        foreach (var visit in (Visit[])[one, two, three]) await visit.ListeningAsync();

        await OpenAsync(one.Page, "Feed");
        await one.Page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).UncheckAsync();
        await one.Page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await one.Page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("95");
        await Button(one.Page, "Save").ClickAsync();
        await Expect(two.Page.Locator("#today .head")).ToContainTextAsync("Formula 95 mL", Soon);
        await Expect(two.Page.Locator("#today")).ToContainTextAsync("Formula 95 mL", Soon);
        await Expect(three.Page.Locator("section[data-day]").First).ToContainTextAsync("1 feed", Soon);
        // Their own page still says it was saved.
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await Expect(one.Page.Locator("#said")).ToContainTextAsync("Feed recorded");
    }

    /// <summary>What's recorded elsewhere comes to the top of Today's recent activity by itself, and pressing anywhere on its row opens it.</summary>
    [Fact]
    public async Task Recent_activity_keeps_itself_up_to_date_and_a_whole_row_opens()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var (pear, egg) = (await api.FoodAsync("Pear"), await api.FoodAsync("Egg"));
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { pear.Id, egg.Id }, MealOfDay = MealOfDay.Lunch, TimeZone = "Australia/Brisbane", Time = Rest.Ago(0.5) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await visit.ListeningAsync();
        var rows = page.Locator("#live-day [data-entry]");
        await Expect(rows).ToHaveCountAsync(1);
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Large, Time = Rest.Ago(0.1) });
        await Expect(rows).ToHaveCountAsync(2, new() { Timeout = 3_000 });
        await Expect(rows.First).ToContainTextAsync("Wet L");
        await Expect(rows.First).ToContainTextAsync("Just now");
        await visit.LooksRightAsync("recent-activity-390");
        // At the end of the row, on its arrow and not its words.
        var row = (await rows.Last.BoundingBoxAsync())!;
        await rows.Last.ClickAsync(new() { Position = new() { X = row.Width - 8, Y = row.Height / 2 } });
        await Expect(page.Locator("#log")).ToContainTextAsync("Pear");
        await Expect(page.Locator("#log")).ToContainTextAsync("Egg");
    }

    [Fact]
    public async Task What_todays_app_logs_is_seen_and_a_form_being_filled_in_is_left_alone()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await visit.ListeningAsync();
        await OpenAsync(page, "Feed");
        await page.GetByLabel("Notes").FillAsync("Half way thr");
        // The panel finishes settling only now, as it can for someone quick.
        await page.EvaluateAsync("() => { const log = document.getElementById('log'); log.dispatchEvent(new CustomEvent('htmx:afterSettle', { bubbles: true, detail: { target: log } })); }");
        await Expect(page.GetByLabel("Notes")).ToBeFocusedAsync();

        // As today's app does: save, then say so.
        await using var db = new NpgsqlConnection(app.Tables);
        await db.OpenAsync(TestContext.Current.CancellationToken);
        await using var log = new NpgsqlCommand("""
            INSERT INTO "FeedingEntries" ("BabyId", "DateTime", "IsBF", "IsEBM", "IsIF", "AmountFormula", "VitaminDAdministered", "CreatedAt", "IsDeleted") VALUES (1, now(), false, false, true, '135', false, now(), false);
            NOTIFY feeding_changed;
            """, db);
        await log.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        await Expect(page.Locator("#today .head")).ToContainTextAsync("Formula 135 mL", Soon);
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("Half way thr");
        await Expect(page.GetByLabel("Notes")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("ough");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#said")).ToContainTextAsync("Feed recorded");
    }

    [Fact]
    public async Task A_change_made_before_it_was_listening_is_caught_up_with()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        var held = new TaskCompletionSource();
        await page.RouteAsync("**/feeding/hubs/live/negotiate**", async r => { await held.Task; await r.ContinueAsync(); });
        await page.ReloadAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 120 });
        await Expect(page.Locator("#today .head")).ToContainTextAsync("No feeds yet");
        held.SetResult();
        await Expect(page.Locator("#today .head")).ToContainTextAsync("Formula 120 mL", Soon);
    }

    /// <summary>The other parent has pressed Awake, with this form open to do the same.</summary>
    [Fact]
    public async Task An_open_sleep_form_follows_what_someone_else_pressed()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await visit.ListeningAsync();
        ILocator InSheet(string name) => page.Locator("#log").GetByRole(AriaRole.Button, new() { Name = name });
        await OpenAsync(page, "Awake");
        await Expect(InSheet("Awake now")).ToBeVisibleAsync();
        sleep.EndTime = Rest.Ago(0);
        await api.PutAsync<Sleep>($"sleeps/{sleep.Id}", sleep);
        await Expect(page.Locator("#log .sleep-says")).ToContainTextAsync("The sleep was ended elsewhere", Soon);
        await Expect(InSheet("Asleep")).ToBeVisibleAsync();
        await Expect(InSheet("Awake now")).ToHaveCountAsync(0);
        // A press meant for the button that was there does nothing yet.
        await Expect(InSheet("Asleep")).ToBeEnabledAsync();
        // One being filled in is left as it is, and it's said.
        await page.Locator("#log summary").ClickAsync();
        await page.Locator("#log [name=start_time]").FillAsync("01:00");
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.01) });
        await Expect(page.Locator("#log .sleep-says")).ToContainTextAsync("A sleep was started elsewhere", Soon);
        await Expect(page.Locator("#log [name=start_time]")).ToHaveValueAsync("01:00");
        await visit.LooksRightAsync("sleep-elsewhere-390");
    }

    /// <summary>A phone's own picker of times closes when the box it was opened from goes.</summary>
    [Fact]
    public async Task An_open_sleep_form_waits_while_its_time_is_being_chosen()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await visit.ListeningAsync();
        await OpenAsync(page, "Sleep");
        var (panel, says) = (page.Locator("#log [data-sleeping]"), page.Locator("#log .sleep-says"));
        var time = panel.Locator("[name=time]").First;
        await time.FocusAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        await Expect(says).ToContainTextAsync("A sleep was started elsewhere", Soon);
        await Expect(time).ToBeFocusedAsync();
        await time.BlurAsync();
        await Expect(panel.GetByRole(AriaRole.Button, new() { Name = "Awake now" })).ToBeVisibleAsync(new() { Timeout = 3_000 });
        // Put back as it was while something is being filled in: there's nothing left to say.
        sleep.EndTime = Rest.Ago(0);
        await api.PutAsync<Sleep>($"sleeps/{sleep.Id}", sleep);
        await Expect(panel.GetByRole(AriaRole.Button, new() { Name = "Asleep" })).ToBeVisibleAsync(new() { Timeout = 3_000 });
        await panel.EvaluateAsync("p => p.querySelector('[name=time]').dispatchEvent(new Event('input', { bubbles: true }))");
        var next = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.01) });
        await Expect(says).ToContainTextAsync("A sleep was started elsewhere", Soon);
        next.EndTime = Rest.Ago(0);
        await api.PutAsync<Sleep>($"sleeps/{next.Id}", next);
        await Expect(says).ToBeEmptyAsync(new() { Timeout = 3_000 });
        await Expect(panel.GetByRole(AriaRole.Button, new() { Name = "Asleep" })).ToBeVisibleAsync();
    }

    /// <summary>Awake was pressed here and saved, and then something went wrong, so the form stayed: nobody else ended it.</summary>
    [Fact]
    public async Task Ones_own_awake_isnt_said_to_be_someone_elses()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false, worker: false);
        var page = visit.Page;
        await visit.ListeningAsync();
        await OpenAsync(page, "Awake");
        visit.Failing = "/feeding/log/sleep/panel";
        await page.RouteAsync("**/feeding/log/sleep/panel", async r =>
        {
            if (r.Request.Method != "POST") { await r.ContinueAsync(); return; }
            await r.FetchAsync();
            await r.FulfillAsync(new() { Status = 500, Body = "", Headers = new Dictionary<string, string> { ["X-Foyer"] = "1" } });
        });
        await page.Locator("#log").GetByRole(AriaRole.Button, new() { Name = "Awake now" }).ClickAsync();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Medium });
        await Expect(page.Locator("#log .sleep-says")).ToHaveTextAsync("The sleep has ended.", new() { Timeout = 3_000 });
        await Expect(page.Locator("#log [data-sleeping]").GetByRole(AriaRole.Button, new() { Name = "Asleep" })).ToBeVisibleAsync();
    }

    /// <summary>Another tab went on to the other child since, who's asleep. "Awake now" here would end their sleep.</summary>
    [Fact]
    public async Task An_open_sleep_form_and_a_foods_page_stay_with_their_child()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var egg = await api.PostAsync<Food>("foods", new Food { Name = "Egg", Tier = FoodTier.Ingredient });
        await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id }, Time = Rest.Ago(1) });
        var second = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        await using var visit = await Visit.StartAsync(Browsers, app, true, 1000, false);
        var (page, other) = (visit.Page, await visit.Page.Context.NewPageAsync());
        await page.GotoAsync(app.Address + "feeding/log/sleep?baby=1");
        await visit.ListeningAsync();
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { BabyId = second, StartTime = Rest.Ago(1) });
        await other.GotoAsync(app.Address + $"feeding/today?baby={second}");
        await page.BringToFrontAsync();
        await api.PostAsync<Nappy>($"nappies?baby_id={second}", new Nappy { Wet = NappySize.Medium });
        await Task.Delay(2_000, TestContext.Current.CancellationToken);
        await Expect(page.Locator("[data-sleeping]").GetByRole(AriaRole.Button, new() { Name = "Asleep" })).ToBeVisibleAsync();
        await Expect(page.Locator("[data-sleeping] [name=baby]").First).ToHaveValueAsync("1");
        await Expect(page.Locator(".sleep-says")).ToHaveTextAsync("");
        // Theirs does change it.
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { BabyId = 1, StartTime = Rest.Ago(0.5) });
        await Expect(page.Locator(".sleep-says")).ToHaveTextAsync("A sleep was started elsewhere.");
        await Expect(page.Locator("[data-sleeping] [name=baby]").First).ToHaveValueAsync("1");

        await page.GotoAsync(app.Address + $"feeding/foods/{egg.Id}?baby=1");
        await visit.ListeningAsync();
        await other.GotoAsync(app.Address + $"feeding/today?baby={second}");
        await page.BringToFrontAsync();
        await Expect(page.Locator("#live-food")).ToContainTextAsync("Ask your doctor");
        await page.EvaluateAsync("() => { document.getElementById('live-food').dataset.old = 'yes'; }");
        await api.PostAsync<Nappy>($"nappies?baby_id={second}", new Nappy { Wet = NappySize.Medium });
        await Expect(page.Locator("#live-food[data-old]")).ToHaveCountAsync(0);
        await Expect(page.Locator("#live-food")).ToContainTextAsync("Ask your doctor");
    }

    /// <summary>The row over the page is drawn without knowing whose it is when that takes too long. The page does know.</summary>
    [Fact]
    public async Task A_last_feed_asked_for_again_is_the_pages_own_childs()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(3) });
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(1) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 1100, false);
        var (page, other) = (visit.Page, await visit.Page.Context.NewPageAsync());
        await page.GotoAsync(app.Address + "feeding/timeline?baby=1");
        await visit.ListeningAsync();
        await other.GotoAsync(app.Address + $"feeding/timeline?baby={second}");
        await page.BringToFrontAsync();
        await page.EvaluateAsync("() => { const last = document.getElementById('live-round'); last.closest('[data-baby]').removeAttribute('data-baby'); last.dataset.at = ''; last.textContent = ''; }");
        await api.PostAsync<Nappy>("nappies?baby_id=1", new Nappy { Wet = NappySize.Medium });
        await Expect(page.Locator("#live-round")).ToContainTextAsync("Wren: last feed 3h", new() { Timeout = 5_000 });
    }

    [Fact]
    public async Task An_entry_open_to_be_changed_is_left_alone()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90 });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        await visit.ListeningAsync();
        await visit.Page.Locator(".over-row").First.ClickAsync();
        await visit.Page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("95");
        feed.FormulaMl = 140;
        await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        await Expect(visit.Page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync("95");
    }

    [Fact]
    public async Task A_page_left_open_past_midnight_becomes_the_new_day()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.Clock.InstallAsync();
        await page.ReloadAsync();
        await visit.ListeningAsync();
        // Nobody says so: the only reason to look again is that the day is over.
        await using var db = new NpgsqlConnection(app.Tables);
        await db.OpenAsync(TestContext.Current.CancellationToken);
        await using var log = new NpgsqlCommand("""
            INSERT INTO "FeedingEntries" ("BabyId", "DateTime", "IsBF", "IsEBM", "IsIF", "AmountFormula", "VitaminDAdministered", "CreatedAt", "IsDeleted") VALUES (1, now(), false, false, true, '135', false, now(), false);
            """, db);
        await log.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await Expect(page.Locator("#today .head")).ToContainTextAsync("No feeds yet");
        await page.Clock.FastForwardAsync("24:00:00");
        await Expect(page.Locator("#today .head")).ToContainTextAsync("Formula 135 mL", Soon);
    }

    [Fact]
    public async Task A_change_that_arrives_mid_tap_doesnt_lose_the_tap()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await visit.ListeningAsync();
        await page.Locator(".quick").GetByRole(AriaRole.Link, new() { Name = "Feed" }).HoverAsync();
        await page.Mouse.DownAsync();
        using (var api = await app.ApiAsync()) await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small });
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        await page.Mouse.UpAsync();
        await Expect(page.Locator("#log form")).ToBeVisibleAsync();
        // And the change is shown once it's let go.
        await Expect(page.Locator("#live-last")).ToContainTextAsync("Wet S");
    }

    [Fact]
    public async Task An_open_dose_form_keeps_up_and_says_when_it_cant()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true })).Id;
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await page.Locator("[name=notes]").FillAsync("Half");
        var state = page.Locator("[data-medicine]");
        await Expect(state).ToContainTextAsync("May be given now");
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = id });
        // As coming back to the phone does; otherwise within half a minute.
        const string Look = "() => document.dispatchEvent(new Event('visibilitychange'))";
        await page.EvaluateAsync(Look);
        await Expect(state).ToContainTextAsync("Wait until");
        Assert.Equal("Half", await page.Locator("[name=notes]").InputValueAsync());
        visit.Failing = "/feeding/medicines/states";
        await page.RouteAsync("**/feeding/medicines/states?*", r => r.AbortAsync());
        await page.EvaluateAsync(Look);
        await Expect(state).ToContainTextAsync("As of ");
        await page.UnrouteAsync("**/feeding/medicines/states?*");
        await page.EvaluateAsync(Look);
        await Expect(state).Not.ToContainTextAsync("As of ");
    }
}
