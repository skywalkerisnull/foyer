using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>A planned meal cooked on a day before it's eaten (ADR-0019): chosen, on its own day's sheet, ready to eat on the others, and away from home.</summary>
[Collection(E2eCollection.Name)]
public sealed class CookAheadJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private static int weekOffset;
    private readonly List<string> planned = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each test has a far-future fortnight of its own, from a Saturday.
    private static DateOnly FreshWeek() => new DateOnly(2057, 1, 6).AddDays(14 * Interlocked.Increment(ref weekOffset));

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private string DayUrl(DateOnly date) => $"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(D(date))}/day/{D(date)}";

    public async ValueTask DisposeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        foreach (var id in planned) await api.DeleteAsync($"mise/v1/meal-entries/{id}?withLeftovers=true", CancellationToken.None);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private static object Fixed(string text, int minutes, int celsius = 0) =>
        new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes }, appliance = celsius > 0 ? "APPLIANCE_OVEN" : "APPLIANCE_UNSPECIFIED", celsius };

    private static async Task<(string Id, string Title)> RecipeAsync(HttpClient api, string name, int celsius, string makes, bool batchable = true)
    {
        var title = $"{name} {Guid.NewGuid().ToString("N")[..4]}";
        var recipe = await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", new
        {
            title, servings = 5, batchable, makesQuantity = makes.Length > 0 ? 1.0 : 0, makesUnit = makes,
            ingredients = new object[] { new { name = "zucchini", quantity = 500.0, unit = "g" }, new { name = "eggs", quantity = 6.0, unit = "" } },
            method = new[] { Fixed("Grate the {zucchini} and whisk the {eggs}.", 25), Fixed("Bake until it's set.", 45, celsius) },
        }, Ct));
        return (recipe["id"]!.GetValue<string>(), title);
    }

    private async Task<string> PlanAsync(HttpClient api, DateOnly date, string recipe, string slot, string serveTime = "")
    {
        var id = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries", new { date = D(date), slot, recipeId = recipe, servings = 4, serveTime }, Ct)))["id"]!.GetValue<string>();
        planned.Add(id);
        return id;
    }

    private static async Task ShotsAsync(IPage page, string name)
    {
        foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await PlanUi.ShotAsync(page, $"ahead-{name}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }
    }

    private static async Task FitsAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>(
            "document.documentElement.scrollWidth <= innerWidth && [...document.querySelectorAll('dialog[open] .btn, dialog[open] input, dialog[open] select, main .btn')].every(b => b.getBoundingClientRect().right <= innerWidth)"), "something runs off the side");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_week_of_lunches_is_planned_cooked_on_sunday_and_ready_on_the_other_days(bool javaScript)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (recipe, title) = await RecipeAsync(api, "Zucchini Quiche", 200, "quiches");
        var (bake, bakeTitle) = await RecipeAsync(api, "Potato Bake", 180, "");
        var week = FreshWeek();
        var (sunday, monday) = (week.AddDays(1), week.AddDays(2));
        await PlanAsync(api, sunday, bake, "MEAL_SLOT_DINNER", "16:45");

        // Cooked before them all, chosen as they're planned.
        var page = await fixture.SignInAsync("aubrey", javaScript, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{D(week)}/add?date={D(monday)}&slot=2&kind=recipe&pick=r:{recipe}&q={Uri.EscapeDataString(title)}");
        var panel = PlanUi.Panel(page);
        await panel.GetByRole(AriaRole.Button, new() { Name = "Weekday lunches (Mon–Fri)" }).ClickAsync();
        await Expect(panel.Locator(".bulk-grid input[name=days]:checked")).ToHaveCountAsync(5);
        await panel.Locator("#ahead-on").SelectOptionAsync(D(sunday));
        if (javaScript)
        {
            await panel.Locator("#ahead-at").FillAsync("15:00");
            await Expect(panel.Locator("#ahead-at")).ToHaveValueAsync("15:00");
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle); // the sheet is drawn again with each change
            await panel.Locator("#ahead-at").EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
            await ShotsAsync(page, "days");
        }

        await FitsAsync(page);
        await panel.Locator("#add-servings").FillAsync("2");
        await panel.Locator("button[name=mode][value=plan]").ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == $"/mise/plan/{D(week)}");
        await Expect(PlanUi.Tile(page, D(sunday))).ToContainTextAsync($"Meal prep: {title}");
        if (javaScript) await ShotsAsync(page, "week");

        // The day it's cooked.
        await page.GotoAsync(DayUrl(sunday));
        var prep = PlanUi.DayPanel(page).Locator(".prep", new() { HasText = title });
        await Expect(prep).ToContainTextAsync("2 quiches · for lunch Monday to Friday");
        if (!javaScript)
        {
            // Without script the time was the home's usual; it's changed here.
            await Expect(prep).ToContainTextAsync("Start at 6:00 pm");
            await prep.Locator("summary", new() { HasText = "Change when" }).ClickAsync();
            await prep.Locator("input[name=at]").FillAsync("15:00");
            await prep.GetByRole(AriaRole.Button, new() { Name = "Save when" }).ClickAsync();
            await page.GotoAsync(DayUrl(sunday));
        }

        await Expect(prep).ToContainTextAsync("Start at 3:00 pm · ready about 4:10 pm");
        // Dinner wants the oven at 180 while it bakes at 200.
        var clash = PlanUi.DayPanel(page).Locator("[data-oven-clash]");
        await Expect(clash).ToContainTextAsync("200 °C");
        await Expect(clash).ToContainTextAsync(bakeTitle);
        await FitsAsync(page);
        if (javaScript)
        {
            await ShotsAsync(page, "prep-day");
            await prep.Locator("summary", new() { HasText = "Change when" }).ClickAsync();
            await ShotsAsync(page, "prep-day-when");
        }

        // The days it's eaten.
        await page.GotoAsync(DayUrl(monday));
        var meal = PlanUi.DayPanel(page).Locator(".planned", new() { HasText = title });
        await Expect(meal.Locator("[data-cooked-ahead]")).ToHaveTextAsync("Cooked ahead on Sunday");
        await Expect(meal.GetByText("Start cooking")).ToHaveCountAsync(0);
        await FitsAsync(page);
        if (javaScript) await ShotsAsync(page, "eating-first");
        await page.GotoAsync(DayUrl(monday.AddDays(1)));
        await Expect(PlanUi.DayPanel(page).Locator(".planned", new() { HasText = title })).ToContainTextAsync("Cooked ahead on Sunday");
        await Expect(PlanUi.DayPanel(page)).Not.ToContainTextAsync("Leftovers:");
        if (javaScript)
        {
            await ShotsAsync(page, "eating-later");
            await page.SetViewportSizeAsync(1440, 900);
            await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{D(week)}");
            await Expect(page.Locator(".board__part", new() { HasText = title })).ToBeVisibleAsync();
            await ShotsAsync(page, "board");
            foreach (var (day, name) in new[] { (sunday, "prep-day-wide"), (monday, "eating-first-wide"), (monday.AddDays(1), "eating-later-wide") })
            {
                await page.GotoAsync(DayUrl(day));
                await Expect(PlanUi.DayPanel(page)).ToContainTextAsync(title);
                await ShotsAsync(page, name);
            }

            await page.SetViewportSizeAsync(320, 700);
            await page.GotoAsync(DayUrl(sunday));
            await FitsAsync(page);
            await ShotsAsync(page, "prep-day-320");
        }

        // On the day after all.
        await page.GotoAsync(DayUrl(monday));
        await meal.GetByRole(AriaRole.Button, new() { Name = $"Cook {title} on the day" }).ClickAsync();
        await page.GotoAsync(DayUrl(sunday));
        await Expect(PlanUi.DayPanel(page).Locator("#day-sunday, .panel-body")).ToBeVisibleAsync();
        await Expect(PlanUi.DayPanel(page).Locator(".prep")).ToHaveCountAsync(0);
        await page.GotoAsync(DayUrl(monday));
        await Expect(meal.GetByText("Start cooking").First).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_planned_meal_is_cooked_ahead_from_its_day_and_the_day_says_why_the_days_stop()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (recipe, title) = await RecipeAsync(api, "Zucchini Slice", 180, "slices");
        var wednesday = FreshWeek().AddDays(4);
        var id = await PlanAsync(api, wednesday, recipe, "MEAL_SLOT_DINNER");
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(DayUrl(wednesday));
        var form = PlanUi.DayPanel(page).Locator($"[data-cook-ahead='{id}']");
        await form.Locator("summary", new() { HasText = "Cook ahead" }).ClickAsync();
        await Expect(form.Locator("option")).ToHaveCountAsync(3);
        await Expect(form.Locator(".field__hint")).ToContainTextAsync("Kept in the fridge for up to 3 days; cook it for the freezer to go earlier.");
        await form.Locator("summary").ScrollIntoViewIfNeededAsync();
        await ShotsAsync(page, "choice");
        await page.SetViewportSizeAsync(1440, 900);
        await form.Locator("summary").ScrollIntoViewIfNeededAsync();
        await ShotsAsync(page, "choice-wide");
        await form.GetByRole(AriaRole.Button, new() { Name = $"Cook {title} then" }).ClickAsync();
        await Expect(page.Locator(".board__part", new() { HasText = title })).ToBeVisibleAsync();
        await page.GotoAsync(DayUrl(wednesday.AddDays(-1)));
        await Expect(PlanUi.DayPanel(page).Locator(".prep")).ToContainTextAsync("for Wednesday's dinner");
    }

    [Fact]
    public async Task Today_its_on_the_cook_tab_home_and_calendar_and_is_ready_to_eat_once_cooked()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (recipe, title) = await RecipeAsync(api, "Zucchini Quiche", 200, "quiches");
        var today = DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd");
        var id = await PlanAsync(api, today.AddDays(1), recipe, "MEAL_SLOT_SNACKS");
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/meal-entries/{id}:cookAhead", new { date = D(today), startTime = "22:00" }, Ct));
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);

        await page.GotoAsync(fixture.BaseUrl + "/");
        await Expect(page.Locator("main")).ToContainTextAsync($"Meal prep: {title}");
        await ShotsAsync(page, "home");
        await page.GotoAsync(fixture.BaseUrl + "/calendar");
        await Expect(page.Locator("main")).ToContainTextAsync($"Meal prep: {title}");
        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        var card = page.Locator(".ahead", new() { HasText = title });
        await Expect(card).ToContainTextAsync("Start at 10:00 pm");
        await ShotsAsync(page, "cook-tab");

        await card.GetByRole(AriaRole.Link, new() { Name = "Start cooking" }).ClickAsync();
        var sheet = page.Locator("dialog#start-panel[open]");
        // Run later in the evening than that, it is late instead.
        if (PlanUi.Now().TimeOfDay < new TimeSpan(21, 55, 0))
        {
            await Expect(sheet.Locator("#serve")).ToHaveValueAsync("23:10");
            await Expect(sheet.Locator(".start-sheet__preview")).ToContainTextAsync("ready 11:10 pm");
            await Expect(sheet.Locator(".start-sheet__when")).ToHaveTextAsync("Start 10:00 pm · ready 11:10 pm");
        }

        await Expect(sheet.GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last).ToBeInViewportAsync(new() { Ratio = 1 });
        await ShotsAsync(page, "start");
        await sheet.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        await Expect(sheet.Locator(".start-sheet__when")).ToContainTextAsync("· ready ");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last.ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/mise/cook/sessions/", StringComparison.Ordinal));
        await page.GotoAsync(new Uri(page.Url).GetLeftPart(UriPartial.Path) + "/finish");
        await page.ClickAsync("#finish");
        await page.WaitForURLAsync(u => u.Contains("/mise/cook?finished=", StringComparison.Ordinal));
        await Expect(page.Locator(".ahead", new() { HasText = title })).ToHaveCountAsync(0);

        await page.GotoAsync(DayUrl(today.AddDays(1)));
        var meal = PlanUi.DayPanel(page).Locator(".planned", new() { HasText = title });
        await Expect(meal).ToContainTextAsync($"Cooked {today:dddd}");
        await Expect(meal.Locator("[data-cook-ahead]")).ToHaveCountAsync(0);
        await ShotsAsync(page, "ready");
    }

    [Fact]
    public async Task Away_from_home_its_todays_cooking_too()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (recipe, title) = await RecipeAsync(api, "Zucchini Quiche", 200, "quiches");
        var today = DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd");
        var id = await PlanAsync(api, today.AddDays(1), recipe, "MEAL_SLOT_SNACKS");
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/meal-entries/{id}:cookAhead", new { date = D(today), startTime = "22:00" }, Ct));
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844, serviceWorker: true);
        const string kept = "async ([path, text]) => { const s = await (await caches.open('foyer-pages-v1')).match(path); return !!s && (await s.text()).includes(text); }";
        await page.UntilAsync(kept, new[] { "/mise/offline/data", id });
        await page.UntilAsync(kept, new[] { "/mise/offline/recipes/" + recipe, title });
        await page.Context.AddCookiesAsync([new() { Name = "test-away", Value = "1", Url = fixture.BaseUrl }]);

        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        var card = page.Locator(".ahead", new() { HasText = title });
        await Expect(card).ToContainTextAsync("Meal prep: ");
        await Expect(card).ToContainTextAsync("Start at 10:00 pm");
        await ShotsAsync(page, "offline");
        await card.GetByText("Start cooking").ClickAsync();
        // Run later in the evening than that, it is late instead.
        if (PlanUi.Now().TimeOfDay < new TimeSpan(21, 55, 0))
        {
            await Expect(page.Locator("#oc-serve")).ToHaveValueAsync("23:10");
            await Expect(page.Locator("#oc-preview")).ToContainTextAsync("ready 11:10 pm");
            await Expect(page.Locator("#oc-times")).ToHaveTextAsync("Start 10:00 pm · ready 11:10 pm");
        }

        await ShotsAsync(page, "offline-start");
    }
}
