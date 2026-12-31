using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Something cooked over days (ADR-0011): written, planned, started, left in the fridge and carried on with, on a phone in light and dark, without
/// JavaScript and away from home.</summary>
[Collection(E2eCollection.Name)]
public sealed class MultiDayJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private readonly List<string> planned = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Eaten in four days, so the dough's day is tomorrow whatever the time is now.
    private static readonly DateOnly Now = DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd");
    private static readonly string EatOn = Now.AddDays(4).ToString("yyyy-MM-dd");

    public async ValueTask DisposeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        foreach (var id in planned) await api.DeleteAsync($"mise/v1/meal-entries/{id}", CancellationToken.None);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private static object Fixed(string text, int minutes) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes } };

    /// <summary>90 minutes' work, 2 to 3 days in the fridge, then 2 hours 40; for dinner in four days.</summary>
    private async Task<(string Title, string Recipe, string Entry, string DoughOn)> PlanPizzaAsync(string? eatOn = null)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var title = "Pizza " + Guid.NewGuid().ToString("N")[..6];
        var recipe = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", new
        {
            title, servings = 4,
            ingredients = new object[] { new { name = "bakers flour", quantity = 500.0, unit = "g" }, new { name = "buttermilk", quantity = 300.0, unit = "ml" }, new { name = "mozzarella", quantity = 250.0, unit = "g" } },
            method = new[]
            {
                Fixed("Mix the {bakers flour} with the {buttermilk} and knead it.", 30), Fixed("Rest, then divide into balls.", 60),
                new { text = "Put the balls in the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 4320, shortestMinutes = 2880, longestMinutes = 4320, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } },
                Fixed("Take the balls out of the fridge.", 120), Fixed("Shape them and top with the mozzarella.", 30), Fixed("Bake.", 10),
            },
        }, Ct)))["id"]!.GetValue<string>();
        var entry = await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries", new { date = eatOn ?? EatOn, slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4, serveTime = "18:30" }, Ct));
        var id = entry["id"]!.GetValue<string>();
        planned.Add(id);
        return (title, recipe, id, entry["parts"]![0]!["date"]!.GetValue<string>());
    }

    private string DayUrl(string date) => $"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(date)}/day/{date}";

    private static async Task ShotsAsync(IPage page, string name)
    {
        foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await PlanUi.ShotAsync(page, $"days-{name}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }
    }

    private static async Task FitsAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>(
            "document.documentElement.scrollWidth <= innerWidth && [...document.querySelectorAll('main .btn, main .rule')].every(b => b.getBoundingClientRect().right <= innerWidth)"), "something runs off the side");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_long_wait_is_written_in_the_editor(bool javaScript)
    {
        var page = await fixture.SignInAsync("aubrey", javaScript, width: 390, height: 844);
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        var title = "Brined chicken " + Guid.NewGuid().ToString("N")[..6];
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "4");
        await StepsUi.FillAsync(page, "Make the brine.", "Refrigerate for 2 to 3 days.", "Roast the chicken.");
        // Offered from its words once the rows are drawn again, and only made one when asked.
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a step" }).ClickAsync();
        await Expect(page.Locator(".steps-editor__offer")).ToContainTextAsync("Sounds like it waits 2 to 3 days in the fridge.");
        await Expect(StepsUi.Timer(page, 2)).ToContainTextAsync("Add timer");
        await page.ClickAsync("#step-2-make-wait");
        await Expect(StepsUi.Timer(page, 2)).ToContainTextAsync("2 to 3 days");
        await Expect(page.Locator(".steps-editor__offer")).ToHaveCountAsync(0);
        var row = page.Locator("#steps-editor li.steps-editor__row:nth-child(2)");
        if (await row.Locator("details.rule-picker").GetAttributeAsync("open") is null) await StepsUi.Timer(page, 2).ClickAsync();
        await Expect(page.Locator("#step-2-wait")).ToBeVisibleAsync();
        await Expect(page.Locator("#step-2-minutes")).ToBeHiddenAsync();
        await page.FillAsync("#step-2-part", "Brine the chicken");
        if (javaScript)
        {
            await ShotsAsync(page, "editor");
            await row.Locator("[data-close-details]").ClickAsync();
            await ShotsAsync(page, "editor-row");
        }
        else
        {
            await StepsUi.Timer(page, 2).ClickAsync(); // only the pill shuts it
        }

        await FitsAsync(page);
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync(title);
        await Expect(page.Locator(".method")).ToContainTextAsync("2 to 3 days in the fridge");
        if (javaScript)
        {
            await page.Locator(".method").ScrollIntoViewIfNeededAsync();
            await ShotsAsync(page, "recipe");
        }
    }

    [Fact]
    public async Task Pizza_is_planned_started_left_in_the_fridge_and_carried_on_with()
    {
        var (title, _, _, doughOn) = await PlanPizzaAsync();
        var dough = $"Make the dough for {DateOnly.Parse(EatOn, System.Globalization.CultureInfo.InvariantCulture):dddd}'s {title.Replace("Pizza", "pizza", StringComparison.Ordinal)}";
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, planRange: null);

        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(doughOn)}");
        var line = PlanUi.Tile(page, doughOn).Locator(".tile__ahead", new() { HasText = title });
        await Expect(line).ToHaveTextAsync(new Regex(Regex.Escape(dough)));
        await line.ScrollIntoViewIfNeededAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "plan");

        // Its day's sheet: when it is can be changed within the wait.
        await PlanUi.Tile(page, doughOn).ClickAsync();
        var part = PlanUi.DayPanel(page).Locator(".part", new() { HasText = title });
        await Expect(part).ToContainTextAsync("6:00 pm");
        await part.Locator("summary", new() { HasText = "Change when" }).ClickAsync();
        await ShotsAsync(page, "day");
        await part.Locator("form[action$='/move'] input[name=at]").FillAsync("19:15");
        await part.Locator("form[action$='/move'] button").First.ClickAsync();
        await Expect(PlanUi.DayPanel(page)).ToHaveCountAsync(0); // answered, and the plan swapped
        await page.GotoAsync(DayUrl(doughOn));
        await Expect(part).ToContainTextAsync("7:15 pm");

        await page.GotoAsync(DayUrl(EatOn));
        var meal = PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title });
        await Expect(meal.Locator(".meal-parts")).ToContainTextAsync("Make the dough");
        await ShotsAsync(page, "meal");

        await page.GotoAsync($"{fixture.BaseUrl}/mise/shopping/{PlanUi.WeekOf(doughOn)}?view=all");
        await Expect(page.Locator(".shopping-item", new() { HasText = "buttermilk" }).Locator(".shopping-item__by").First).ToContainTextAsync("Needed by");
        await ShotsAsync(page, "shopping");

        // Started today, a day early: what's next is worked out from now.
        await page.GotoAsync(DayUrl(doughOn));
        await part.GetByRole(AriaRole.Link, new() { Name = "Start cooking" }).ClickAsync();
        var sheet = page.Locator("dialog#start-panel[open]");
        await Expect(sheet.Locator(".start-sheet__parts input[value='1']")).ToBeCheckedAsync();
        await sheet.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        await Expect(sheet.Locator(".cook-timeline__day")).ToHaveCountAsync(2);
        await ShotsAsync(page, "start");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last.ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/mise/cook/sessions/", StringComparison.Ordinal));
        var cook = new Uri(page.Url).GetLeftPart(UriPartial.Path);

        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 1 of 6");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "bakers flour" }).Locator("visible=true").First.ClickAsync();
        await page.Locator("#next").ClickAsync();
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 2 of 6");
        await page.WaitForTimeoutAsync(1000); // the second tap of a double tap on Next is ignored
        await page.Locator("#next").ClickAsync();
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 3 of 6");
        await Expect(page.Locator("#next")).ToContainTextAsync("Done for now");
        await FitsAsync(page);
        await ShotsAsync(page, "wait");
        await page.WaitForTimeoutAsync(1000);
        await page.Locator("#next").ClickAsync();
        await Expect(page.Locator(".cook-resting h2")).ToHaveTextAsync("That's it for now");
        await FitsAsync(page);
        await ShotsAsync(page, "resting");

        await page.ClickAsync("#back-to-cook");
        var resting = page.Locator(".cook-resting-card", new() { HasText = title });
        await Expect(resting).ToContainTextAsync("Next");
        await ShotsAsync(page, "cook-tab");
        await page.GotoAsync(DayUrl(doughOn));
        await Expect(part.Or(PlanUi.DayPanel(page).Locator("h2")).First).ToBeVisibleAsync();

        // Days later (well, now): on with it, the flour still ticked.
        await page.GotoAsync(cook);
        await page.ClickAsync("#carry-on");
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 4 of 6");
        await ShotsAsync(page, "carried-on");
        await page.GotoAsync(cook + "/steps");
        await Expect(page.Locator(".cook-steplist__part")).ToHaveCountAsync(2);
        await ShotsAsync(page, "steps");
        await page.GotoAsync(cook + "/ingredients");
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "bakers flour" }).Locator("visible=true").First).ToHaveAttributeAsync("aria-checked", "true");
    }

    [Fact]
    public async Task Planned_too_late_it_says_the_soonest_and_can_still_be_cooked()
    {
        var tomorrow = Now.AddDays(1).ToString("yyyy-MM-dd");
        var (title, _, entry, _) = await PlanPizzaAsync(tomorrow);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(DayUrl(tomorrow));
        var meal = PlanUi.DayPanel(page).Locator(".entry:not(.part)", new() { HasText = title });
        await Expect(meal.Locator(".part__late")).ToContainTextAsync("at the soonest");
        await Expect(meal.Locator($"a[href*='{entry}']").First).ToBeVisibleAsync();
        await ShotsAsync(page, "late");
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await ShotsAsync(page, "today");

        // Foyer's home and calendar have today's part too.
        await page.GotoAsync(fixture.BaseUrl + "/");
        await Expect(page.Locator("main")).ToContainTextAsync("Today, for later");
        await ShotsAsync(page, "home");
        await page.GotoAsync(fixture.BaseUrl + "/calendar");
        await Expect(page.Locator("main")).ToContainTextAsync("Make the dough for tomorrow's pizza".Replace("tomorrow", DateOnly.Parse(tomorrow, System.Globalization.CultureInfo.InvariantCulture).ToString("dddd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task It_all_works_as_plain_forms()
    {
        var (title, _, _, doughOn) = await PlanPizzaAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: false, width: 390, height: 844);
        var part = PlanUi.DayPanel(page).Locator(".part", new() { HasText = title });
        await page.GotoAsync(DayUrl(doughOn));
        await part.Locator("summary", new() { HasText = "Change when" }).ClickAsync();
        await part.Locator("form[action$='/move'] input[name=at]").FillAsync("20:00");
        await part.Locator("form[action$='/move'] button").First.ClickAsync();
        await page.GotoAsync(DayUrl(doughOn));
        await Expect(part).ToContainTextAsync("8:00 pm");
        await part.Locator("summary", new() { HasText = "Change when" }).ClickAsync();
        await part.GetByRole(AriaRole.Button, new() { Name = "Back to the usual time" }).ClickAsync();
        await page.GotoAsync(DayUrl(doughOn));
        await Expect(part).ToContainTextAsync("6:00 pm");

        await part.GetByRole(AriaRole.Button, new() { Name = "Done: " }).ClickAsync();
        // Done now, so its day is the one its 90 minutes' work began on: yesterday, just after midnight.
        var began = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).AddMinutes(-90);
        await page.GotoAsync(DayUrl(began.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        await Expect(part).ToContainTextAsync("Done ");
        await part.GetByRole(AriaRole.Button, new() { Name = "Not done after all" }).ClickAsync();
        await page.GotoAsync(DayUrl(doughOn));
        await Expect(part).ToContainTextAsync("6:00 pm");

        await part.GetByRole(AriaRole.Link, new() { Name = "Start cooking" }).ClickAsync();
        await page.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last.ClickAsync();
        await page.Locator(".start-confirm").GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last.ClickAsync(); // "Ready to start?"
        await page.WaitForURLAsync(u => u.Contains("/mise/cook/sessions/", StringComparison.Ordinal));
        for (var i = 1; i <= 3; i++)
        {
            await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync($"Step {i} of 6");
            await page.Locator("#next").ClickAsync();
        }
        await Expect(page.Locator(".cook-resting h2")).ToHaveTextAsync("That's it for now");
        await page.ClickAsync("#not-yet");
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 3 of 6");
        await page.Locator("#next").ClickAsync();
        await page.ClickAsync("#carry-on");
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 4 of 6");
    }

    [Fact]
    public async Task Its_first_part_is_done_away_from_home_and_known_on_return()
    {
        var (title, recipe, entry, doughOn) = await PlanPizzaAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, serviceWorker: true);
        await page.UntilAsync("async ([path, text]) => { const s = await (await caches.open('foyer-pages-v1')).match(path); return !!s && (await s.text()).includes(text); }", new[] { "/mise/offline/data", entry });
        await page.UntilAsync("async ([path, text]) => { const s = await (await caches.open('foyer-pages-v1')).match(path); return !!s && (await s.text()).includes(text); }", new[] { "/mise/offline/recipes/" + recipe, title });
        await page.Context.AddCookiesAsync([new() { Name = "test-away", Value = "1", Url = fixture.BaseUrl }]);

        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipe}/prep?entry={entry}&week={EatOn}&early=1");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        await page.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        // The first part is 90 minutes' work, so late in the evening the balls go in the fridge on the next day.
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        await Expect(page.Locator("#oc-preview .cook-timeline__day")).ToHaveCountAsync(now.AddMinutes(90).Date == now.Date ? 2 : 3);
        await ShotsAsync(page, "offline-start");
        await page.ClickAsync("#oc-start");
        await Expect(page.Locator("#step-h")).ToHaveTextAsync("Step 1 of 6");
        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).ClickAsync();
        await Expect(page.Locator("#step-h")).ToHaveTextAsync("Step 2 of 6");
        await page.WaitForTimeoutAsync(1000);
        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).ClickAsync();
        await Expect(page.Locator("#step-h")).ToHaveTextAsync("Step 3 of 6");
        await page.WaitForTimeoutAsync(1000);
        await FitsAsync(page);
        await ShotsAsync(page, "offline-wait");
        await page.GetByRole(AriaRole.Button, new() { Name = "Done for now" }).ClickAsync();
        await Expect(page.Locator("#offline-cook")).ToContainTextAsync("That's it for now");
        await FitsAsync(page);
        await ShotsAsync(page, "offline-resting");
        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        await Expect(page.Locator("#offline-cook, main").First).ToContainTextAsync("Carry on later");
        await Expect(page.Locator(".cook-view__section", new() { HasText = "Carry on later" })).ToContainTextAsync(title);
        await Expect(page.Locator(".cook-view__section", new() { HasText = "Cooking now" }).Filter(new() { HasText = title })).ToHaveCountAsync(0);
        await ShotsAsync(page, "offline-cook-tab");

        await page.Context.ClearCookiesAsync(new() { Name = "test-away" });
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await page.UntilAsync("() => document.readyState === 'complete' && !document.documentElement.hasAttribute('data-saved') && JSON.parse(localStorage.getItem('foyer.outbox') || '[]').length === 0");
        using var api = await fixture.ApiClientAsync("parent");
        var week = await ReadAsync(await api.GetAsync($"mise/v1/weeks/{PlanUi.WeekOf(EatOn)}", Ct));
        var stored = week["entries"]!.AsArray().Single(e => e!["id"]!.GetValue<string>() == entry)!;
        Assert.NotNull(stored["parts"]![0]!["doneTime"]);
        Assert.NotNull(doughOn);
    }

    /// <summary>For tonight, and no meal on the plan; four steps in, with a timer going, the recipe's sixth step becomes a wait of 2 to 3 days.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_recipe_changed_while_its_cooked_goes_on_and_rests_for_days(bool javaScript)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var title = "Flatbread " + Guid.NewGuid().ToString("N")[..6];
        static object Untimed(string text) => new { text, timing = new { kind = "STEP_TIMING_KIND_NONE" } };
        object Recipe(bool waits) => new
        {
            title, servings = 4, ingredients = new[] { new { name = "flour", quantity = 500.0, unit = "g" } },
            method = new[]
            {
                Fixed("Mix the flour and water.", 10), Fixed("Rest.", 20), Fixed("Knead.", 10), Fixed("Leave it to rise.", 60), Untimed("Divide into balls."),
                waits ? new { text = "Into the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 4320, shortestMinutes = 2880, longestMinutes = 4320, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } } : Untimed("Into the fridge."),
                Fixed("Take the balls out.", 120), Fixed("Shape them.", 20), Fixed("Bake.", 10),
            },
        };
        var recipe = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", Recipe(false), Ct)))["id"]!.GetValue<string>();
        var id = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/cook-sessions", new { recipeId = recipe, serveTime = DateTimeOffset.UtcNow.AddHours(1).ToString("O") }, Ct)))["id"]!.GetValue<string>();
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/cook-sessions/{id}/timers:start", new { stepNumber = 4 }, Ct));
        for (var n = 1; n <= 4; n++) await ReadAsync(await api.PostAsJsonAsync($"mise/v1/cook-sessions/{id}/steps/{n}:complete", new { }, Ct));
        await ReadAsync(await api.PutAsJsonAsync($"mise/v1/recipes/{recipe}", Recipe(true), Ct));

        var page = await fixture.SignInAsync("aubrey", javaScript: javaScript, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/cook/sessions/{id}?step=5");
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 5 of 9");
        if (javaScript) await ShotsAsync(page, "changed-mid-cook");
        await page.Locator("#next").ClickAsync();
        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 6 of 9");
        if (javaScript) await ShotsAsync(page, "changed-wait");
        await page.Locator("#next").ClickAsync();
        var resting = page.Locator(".cook-resting");
        await Expect(resting.Locator("h2")).ToHaveTextAsync("That's it for now");
        await Expect(resting).ToContainTextAsync(new System.Text.RegularExpressions.Regex($"Next: ({Now.AddDays(2):dddd d}|{Now.AddDays(3):dddd d}),"));
        // No phone here to remind anyone by.
        await Expect(resting).Not.ToContainTextAsync("reminds you");
        await FitsAsync(page);
        if (javaScript) await ShotsAsync(page, "changed-resting");
        await page.ClickAsync("#back-to-cook");
        await Expect(page.Locator(".cook-resting-card", new() { HasText = title })).ToBeVisibleAsync();
        if (javaScript) await ShotsAsync(page, "changed-cook-tab");
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/cook-sessions/{id}:finish", new { }, Ct));
    }
}
