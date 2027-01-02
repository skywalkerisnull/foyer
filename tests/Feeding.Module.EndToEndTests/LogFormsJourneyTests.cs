using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>What the scripts add to the log forms, as today's app's sheets have it.</summary>
public class LogFormsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static ILocator Food(IPage page, string name) => page.GetByRole(AriaRole.Checkbox, new() { Name = name, Exact = true });

    [Theory, InlineData(390, true), InlineData(1280, false)]
    public async Task The_guides_own_amount_is_put_in_by_a_press(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        foreach (var (kg, days) in new[] { (3.4, 130), (6, 45), (6.6, 2) }) await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = kg, Time = Rest.Ago(24 * days) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await OpenAsync(page, "Feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        var guide = page.Locator("#log .if-formula [data-suggest]");
        var ml = await guide.GetAttributeAsync("data-suggest");
        await Expect(guide).ToContainTextAsync($"The guide is {ml} mL a feed, for 6.6 kg");
        await visit.LooksRightAsync($"plog-suggest-{width}");
        await Button(page, $"Suggest {ml} mL").ClickAsync();
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync(ml!);
        // Expressed milk goes by the formula's guide too, and says whose it is.
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).UncheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Expressed" }).CheckAsync();
        await Expect(page.Locator("#log .if-ebm [data-suggest]")).ToContainTextAsync($"The formula guide is {ml} mL a feed, for 6.6 kg");
        await Button(page, $"Suggest {ml} mL").ClickAsync();
        await Expect(page.GetByLabel("Expressed milk, mL", new() { Exact = true })).ToHaveValueAsync(ml!);
        await visit.LooksRightAsync($"plog-suggest-ebm-{width}");
        // The amount is for one feed. What's in one bottle isn't put in the other as well.
        await page.GetByLabel("Expressed milk, mL", new() { Exact = true }).FillAsync("50");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        var rest = int.Parse(ml!, System.Globalization.CultureInfo.InvariantCulture) - 50;
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("");
        await Expect(page.Locator("#log .if-formula .suggest")).ToHaveTextAsync($"Suggest {rest} mL");
        await page.Locator("#log .if-formula .suggest").ClickAsync();
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync($"{rest}");
        // With a whole feed in the one there's none to suggest for the other, and what's typed there stays.
        await page.GetByLabel("Expressed milk, mL", new() { Exact = true }).FillAsync(ml!);
        await Expect(page.Locator("#log .if-formula .suggest")).ToBeHiddenAsync();
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync($"{rest}");
        await page.GetByLabel("Expressed milk, mL", new() { Exact = true }).FillAsync("50");
        await Expect(page.GetByLabel("Expressed milk, mL", new() { Exact = true })).ToHaveValueAsync("50");
    }

    [Fact]
    public async Task A_feeds_length_is_moved_before_its_ended()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(12.2 / 60) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("Still feeding") }).ClickAsync();
        var (count, end) = (page.Locator(".going .count"), page.Locator(".going .btn.p"));
        await Expect(Button(page, "Back to when it began")).ToBeDisabledAsync();
        await Button(page, "5 minutes less").ClickAsync();
        await Expect(count).ToHaveTextAsync(new Regex("^0[78]:\\d\\d$"));
        await Expect(end).ToHaveTextAsync(new Regex("End feed, save [78]m"));
        await visit.LooksRightAsync("plog-shift-390");
        await Button(page, "Start again from nothing").ClickAsync();
        await Expect(count).ToHaveTextAsync(new Regex("^00:\\d\\d$"));
        await Expect(Button(page, "1 minute less")).ToBeDisabledAsync();
        await Button(page, "Back to when it began").ClickAsync();
        await Expect(count).ToHaveTextAsync(new Regex("^1[23]:\\d\\d$"));
        await Button(page, "5 minutes more").ClickAsync();
        await Button(page, "1 minute more").ClickAsync();
        await end.ClickAsync();
        await Expect(page.Locator("#said")).ToContainTextAsync("Saved");
        Assert.InRange((await api.GetAsync<Feed>($"feeds/{feed.Id}")).BreastMinutes, 18, 19);
    }

    /// <summary>What the clock was moved to is what's saved, whichever button saves it, and a feed isn't 0 minutes long.</summary>
    [Theory, InlineData("5 minutes more", false, 17), InlineData("Start again from nothing", true, 1)]
    public async Task A_moved_length_is_never_dropped(string move, bool end, int minutes)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(12.2 / 60) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("Still feeding") }).ClickAsync();
        await Button(page, move).ClickAsync();
        await (end ? page.Locator(".going .btn.p") : Button(page, "Save")).ClickAsync();
        await Expect(page.Locator("#said")).ToContainTextAsync("Saved");
        Assert.InRange((await api.GetAsync<Feed>($"feeds/{feed.Id}")).BreastMinutes, minutes, minutes + 1);
    }

    /// <summary>The page's clock is where home is, and the phone is somewhere else.</summary>
    [Theory, InlineData(390, false), InlineData(1280, true)]
    public async Task A_sleep_says_how_long_as_its_set(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await OpenAsync(page, "Sleep");
        var start = page.Locator("#log form").First;
        await Expect(start.Locator("[data-ago]")).ToHaveTextAsync("Starting now");
        await start.GetByRole(AriaRole.Button, new() { Name = "15 minutes earlier" }).ClickAsync();
        await start.GetByRole(AriaRole.Button, new() { Name = "5 minutes earlier", Exact = true }).ClickAsync();
        // A moment less than 20 when the minute has just begun.
        await Expect(start.Locator("[data-ago]")).ToHaveTextAsync(new Regex("Back-timed (19|2[01])m"));

        await page.GetByText("Add one that's over").ClickAsync();
        var (length, past) = (page.Locator("[data-length]"), page.Locator("#log form").Last);
        async Task SetAsync(string from, string to)
        {
            foreach (var (name, value) in new[] { ("start_date", from[..10]), ("start_time", from[11..]), ("end_date", to[..10]), ("end_time", to[11..]) }) await past.Locator($"[name={name}]").FillAsync(value);
        }

        await SetAsync("2026-07-01T22:00", "2026-07-01T23:20");
        await Expect(length).ToHaveTextAsync("Length 1h 20m");
        await visit.LooksRightAsync($"plog-sleep-{width}");
        // Clocks went back an hour that night: seven by the clock was eight asleep.
        await SetAsync("2026-04-04T23:00", "2026-04-05T06:00");
        await Expect(length).ToHaveTextAsync("Length 8h");
        await SetAsync("2026-07-02T22:00", "2026-07-02T06:00");
        await Expect(length).ToHaveTextAsync("It ends before it starts. Change either time before saving.");
        await visit.LooksRightAsync($"plog-sleep-wrong-{width}");
        await past.Locator("[name=end_time]").FillAsync("");
        await Expect(length).ToHaveTextAsync("");

        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1.34) });
        await page.GotoAsync(app.Address + "feeding/today");
        await OpenAsync(page, "Awake");
        await Expect(page.Locator(".going time[data-clock]")).ToHaveTextAsync(new Regex("^1:2\\d:\\d\\d$"));
        await visit.LooksRightAsync($"plog-asleep-{width}");
        await page.Locator("#log .btn.p").First.ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("Awake 0m");
    }

    [Theory, InlineData(390, true), InlineData(1280, false)]
    public async Task The_meal_goes_by_the_time_until_its_chosen_and_foods_go_in_order(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var foods = new Dictionary<string, int>();
        foreach (var name in (string[])["Pear", "Apple", "Yoghurt", "Banana"]) foods[name] = (await api.FoodAsync(name)).Id;
        await api.FoodAsync("Egg", allergen: true);
        await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = foods["Apple"] } } });
        foreach (var (name, ago) in new[] { ("Yoghurt", 24), ("Pear", 72), ("Banana", 48) })
            await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(ago), TimeZone = "UTC", FoodIds = { foods[name] } });
        await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { foods["Yoghurt"] } });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await OpenAsync(page, "Solids");
        var time = page.Locator("#log [name=time]");
        ILocator Meal(string name) => page.GetByRole(AriaRole.Radio, new() { Name = name });
        await Expect(Meal("By the time")).ToBeHiddenAsync();
        foreach (var (at, meal) in new[] { ("09:59", "Breakfast"), ("10:00", "Lunch"), ("14:00", "Snack"), ("17:00", "Dinner") })
        {
            await time.FillAsync(at);
            await Expect(Meal(meal)).ToBeCheckedAsync();
        }

        await page.Locator("#log .seg label", new() { HasText = "Snack" }).ClickAsync();
        await time.FillAsync("08:00");
        await Expect(Meal("Snack")).ToBeCheckedAsync();

        var names = page.Locator("#log .finds .name:visible");
        var order = page.GetByLabel("Order", new() { Exact = true });
        await Food(page, "Pear").CheckAsync();
        await order.SelectOptionAsync("A to Z");
        await Expect(names).ToHaveTextAsync(["Porridge", "Apple", "Banana", "Egg", "Pear", "Yoghurt"]);
        await page.Locator("dialog.fd-sheet").EvaluateAsync("d => d.scrollTop = 0");
        await visit.LooksRightAsync($"plog-order-{width}");
        // Never first for having been had last, once it's been reacted to.
        await order.SelectOptionAsync("Recent");
        await Expect(names).ToHaveTextAsync(["Banana", "Pear", "Apple", "Egg", "Porridge", "Yoghurt"]);
        await Expect(Food(page, "Pear")).ToBeCheckedAsync();
        await order.SelectOptionAsync("Suggested");
        await Expect(page.Locator("#log .finds .sub").First).ToBeVisibleAsync();
        await Expect(page.Locator("#log .picks.all")).ToHaveCountAsync(0);

        // What isn't there is added from the search, one after another, and can be taken out.
        var find = page.GetByRole(AriaRole.Searchbox);
        await find.FillAsync("Kiwi");
        await Button(page, "Add “Kiwi”").ClickAsync();
        await find.FillAsync("Cashew");
        await find.PressAsync("Enter");
        await Expect(page.Locator(".tray")).ToContainTextAsync("Chosen: 3");
        await Expect(page.Locator("#log .new:visible")).ToHaveCountAsync(3);
        await page.Locator("#log [name=new_allergen_2]").CheckAsync();
        await visit.LooksRightAsync($"plog-new-{width}");
        await Button(page, "Take out Kiwi").ClickAsync();
        await Expect(page.Locator(".tray")).ToContainTextAsync("Chosen: 2");

        // Then the reaction to it, in the same sheet. Yesterday's, as 8 this morning is still to come when this runs at night.
        var date = page.Locator("#log [name=date]");
        await date.FillAsync(DateOnly.Parse(await date.InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        await Button(page, "Save, then log a reaction").ClickAsync();
        await Expect(page.Locator("#log .done")).ToContainTextAsync("The meal is recorded");
        await Expect(Food(page, "Cashew")).ToBeCheckedAsync();
        await Expect(page.Locator("#log [name=time]")).ToHaveValueAsync("08:00");
        await page.Locator("dialog.fd-sheet").EvaluateAsync("d => d.scrollTop = 0");
        await visit.LooksRightAsync($"plog-then-reaction-{width}");
        Assert.True((await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Cashew").Allergen);
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task The_forms_and_the_plan_fit(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var (egg, porridge) = ((await api.FoodAsync("Scrambled egg", allergen: true)).Id, (await api.FoodAsync("Porridge")).Id);
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, VitaminD = true });
        foreach (var (day, meal, food) in new[] { (0, MealOfDay.Dinner, porridge), (1, MealOfDay.Breakfast, egg), (1, MealOfDay.Snack, porridge) })
            await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{DateTime.UtcNow.AddDays(day):yyyy-MM-dd}", MealOfDay = meal, Items = { new PlannedItem { FoodId = food } } });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/solids/plan");
        await visit.LooksRightAsync(Named("plog-plan", script, width));
        if (width == 390) Assert.True(await page.Locator("#live-plan .plan-day").Nth(4).EvaluateAsync<bool>("d => d.getBoundingClientRect().top < 760"), "The fifth day isn't in view.");
        foreach (var kind in (string[])["feed", "nappy", "measurement", "event"])
        {
            await page.GotoAsync(app.Address + "feeding/log/" + kind);
            await visit.LooksRightAsync(Named("plog-" + kind, script, width));
            if (kind != "nappy") continue;
            var (none, large) = (await page.Locator(".seg.even label").Nth(0).BoundingBoxAsync(), await page.Locator(".seg.even label").Nth(3).BoundingBoxAsync());
            Assert.Equal(none!.Y, large!.Y);
            await page.GetByRole(AriaRole.Radio, new() { Name = "Medium" }).First.CheckAsync();
        }
    }

    [Theory, InlineData(390, false), InlineData(1280, true)]
    public async Task An_entry_is_changed_in_the_sheet_over_its_list(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(0.2) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        var list = app.Address + "feeding/timeline?view=list";
        await page.GotoAsync(list);
        var row = page.Locator($"[data-entry=feed-{feed.Id}]").First;
        await row.GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Change a feed" })).ToBeVisibleAsync();
        await visit.LooksRightAsync($"plog-edit-{width}");
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("lots");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#log #formula_ml-error")).ToHaveTextAsync("Enter a whole number.");
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("95");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(row).ToContainTextAsync("95 mL");
        await Expect(page).ToHaveURLAsync(list);
        // What was swapped in opens there as well. Closing leaves it be.
        await row.GetByRole(AriaRole.Link).ClickAsync();
        await page.Locator("dialog").GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(page).ToHaveURLAsync(list);
    }

    /// <summary>The server stops, so the sheet can't be had: the meal waits on the phone, and the reaction form has what was in it.</summary>
    [Fact]
    public async Task With_no_connection_the_reaction_still_has_what_was_eaten()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        int egg, oats, porridge;
        using (var api = await app.ApiAsync())
        {
            (egg, oats) = ((await api.FoodAsync("Egg")).Id, (await api.FoodAsync("Oats")).Id);
            porridge = (await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats } } })).Id;
        }

        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, true);
        var page = visit.Page;
        for (var tries = 0; !await page.EvaluateAsync<bool>("async () => { const kept = (await (await caches.open('foyer-pages-v1')).keys()).map(r => new URL(r.url).pathname); return ['solids', 'reaction'].every(p => kept.includes('/feeding/log/' + p)); }"); tries++)
        {
            Assert.True(tries < 225, "The pages were never kept.");
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + $"feeding/log/solids?food={egg}&meal={porridge}");
        await page.GetByLabel("Something new").FillAsync("Kiwi");
        await page.Locator("[name=time]").FillAsync("00:05");
        await Button(page, "Save, then log a reaction").ClickAsync();
        await Expect(page.Locator(".kept-meal")).ToContainTextAsync("Kiwi can't be chosen until it's sent");
        foreach (var food in new[] { egg, oats }) await Expect(page.Locator($"[name=food_ids][value='{food}']")).ToBeCheckedAsync();
        await Expect(page.Locator("[name=time]")).ToHaveValueAsync("00:05");
        await visit.LooksRightAsync("plog-offline-reaction-390");
        Assert.Equal(1, await page.EvaluateAsync<int>("() => foyer.waiting().length"));
    }
}
