using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>
/// A roast planned from its choices: found as a recipe, its vegetables picked, weighed at the shop, and a side added at the start sheet. With and without
/// script, and the weight with no connection. On Mondays six weeks or so away, or tomorrow for the shop.
/// </summary>
[Collection(E2eCollection.Name)]
public sealed class RoastChoicesJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private static readonly DateOnly Monday = DateOnly.ParseExact(PlanUi.WeekOf(PlanUi.Today()), "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(44);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string tag = Guid.NewGuid().ToString("N")[..6];
    private readonly List<string> made = [];

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string Url(string path) => fixture.BaseUrl + "/mise" + path;

    public async ValueTask DisposeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        foreach (var one in Enumerable.Reverse(made)) await api.DeleteAsync($"mise/v1/{one}", CancellationToken.None);
    }

    private async Task<string> MakeAsync(string what, object body)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var response = await api.PostAsJsonAsync($"mise/v1/{what}", body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        var id = JsonNode.Parse(text)!["id"]!.GetValue<string>();
        made.Add($"{what}/{id}");
        return id;
    }

    /// <summary>A beef roast with a guide, vegetables to pick from, mash, and a pepper sauce; what's usual is the roast and the vegetables.</summary>
    private async Task<(string Meal, string Roast)> RoastAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var guide = JsonNode.Parse(await api.GetStringAsync("mise/v1/roast-profiles", Ct))!["profiles"]!.AsArray().First(p => p!["name"]!.GetValue<string>().StartsWith("Beef", StringComparison.Ordinal) && p["timings"]!.AsArray().Count > 1)!["id"]!.GetValue<string>();
        static object Pick(string name, double grams, bool usual) => new { name, quantity = grams, unit = "g", pickGroup = "Vegetables", pickedByDefault = usual };
        async Task<string> Side(string title, string line, string course) => await MakeAsync("recipes", new { title = $"{title} {tag}", servings = 4, course, ingredients = new[] { new { name = line, quantity = 400, unit = "g" } }, steps = new[] { "Cook it." } });
        static object Choice(string recipe, string part, bool usual) => new { line = new { meal = new { part = "MEAL_PART_KIND_" + part, recipeId = recipe, make = true } }, usual };

        var roast = await MakeAsync("recipes", new { title = $"Beef roast {tag}", servings = 4, course = "COURSE_MAIN", roastProfileId = guide, ingredients = new[] { new { name = $"beef topside {tag}", quantity = 2000, unit = "g" }, new { name = "salt", quantity = 10, unit = "g" } }, steps = new[] { "Roast it." } });
        var vegetables = await MakeAsync("recipes", new { title = $"Vegetables {tag}", servings = 4, course = "COURSE_SIDE", ingredients = new[] { Pick("pumpkin", 600, true), Pick("parsnips", 300, true), Pick("beetroot", 300, false) }, steps = new[] { "Roast them." } });
        var (mash, sauce) = (await Side("Mash", "potatoes", "COURSE_SIDE"), await Side("Pepper sauce", "cream", "COURSE_SAUCE"));
        var meal = await MakeAsync("saved-meals", new
        {
            name = $"Sunday roast {tag}",
            parts = new object[]
            {
                new { kind = "MEAL_PART_KIND_MAIN", choices = new[] { Choice(roast, "MAIN", true) } },
                new { kind = "MEAL_PART_KIND_SIDE", pickMany = true, choices = new[] { Choice(vegetables, "SIDE", true), Choice(mash, "SIDE", false) } },
                new { kind = "MEAL_PART_KIND_SAUCE", pickMany = true, choices = new[] { Choice(sauce, "SAUCE", false) } },
            },
        });
        return (meal, roast);
    }

    private static async Task ShotsAsync(IPage page, string name, bool tall = true)
    {
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is not { Length: > 0 }) return;
        var (width, height) = (page.ViewportSize!.Width, page.ViewportSize.Height);
        if (tall) await page.SetViewportSizeAsync(width, 1900);
        foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await page.WaitForTimeoutAsync(400);
            await PlanUi.ShotAsync(page, $"roast-{name}-{width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }

        await page.SetViewportSizeAsync(width, height);
    }

    private static async Task FitsAsync(IPage page) => Assert.Equal("", await page.EvaluateAsync<string>("""
        [...(document.documentElement.scrollWidth > innerWidth ? ['the page'] : []),
         ...[...document.querySelectorAll('main :is(.btn, .btn-icon, .input, .select, .chip)')].filter(b => b.checkVisibility() && b.getBoundingClientRect().right > innerWidth).map(b => b.outerHTML.slice(0, 200))].join('\n')
        """));

    [Theory]
    [InlineData(true, 390)]
    [InlineData(false, 320)]
    [InlineData(true, 1440)]
    public async Task A_roast_is_chosen_weighed_at_the_shop_and_given_another_side_at_the_stove(bool script, int width)
    {
        var (_, roast) = await RoastAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: script, width: width, height: 844);

        // The roast by itself can be ticked as ever; under it is the meal it's the main of.
        await page.GotoAsync(Url($"/plan/{PlanUi.WeekOf(D(Monday))}/add?date={D(Monday)}&slot=3&kind=recipe&q={tag}"));
        await Expect(page.Locator($"#pick-r-{roast}")).ToHaveCountAsync(1);
        await ShotsAsync(page, "1-add");
        await page.Locator(".add-choice__within").ClickAsync();
        await Expect(page.Locator("h1:visible")).ToContainTextAsync($"Sunday roast {tag}");

        // What the vegetables are picked from is under them, and under the mash is nothing.
        ILocator Chip(string text) => page.Locator("#meal-form label.chip", new() { HasText = text });
        await Expect(Chip("Pumpkin").Locator("input")).ToBeCheckedAsync();
        await Chip("Beetroot").ClickAsync();
        await Chip("Parsnips").ClickAsync();
        await page.Locator(".meal-made__done select").SelectOptionAsync(new SelectOptionValue { Label = "Medium" });
        // Taking the vegetables off takes that with it.
        await Chip($"Vegetables {tag}").ClickAsync();
        await Expect(Chip("Beetroot")).ToBeHiddenAsync();
        await Chip($"Vegetables {tag}").ClickAsync();
        await Expect(Chip("Beetroot").Locator("input")).ToBeCheckedAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "2-choose");
        // The button's in sight from the top, and has the name as it was typed.
        await page.EvaluateAsync("document.querySelector('main').scrollTo(0, 0)");
        var plan = page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = $"Plan Sunday roast {tag}", Exact = true });
        await Expect(plan).ToBeInViewportAsync(new() { Ratio = 1 });
        await ShotsAsync(page, "2-choose-top", tall: false);
        await plan.ClickAsync();
        await page.WaitForURLAsync(u => !u.Contains("/meal/", StringComparison.Ordinal));

        // At the shop: what was picked, and the weight on the pack before it's ticked and after.
        await page.GotoAsync(Url($"/shopping/{PlanUi.WeekOf(D(Monday))}"));
        await Expect(page.Locator("#shopping-items")).ToContainTextAsync("eetroot");
        await Expect(page.Locator("#shopping-items")).Not.ToContainTextAsync("arsnips");
        var beef = page.Locator(".shopping-item, li, .row").Filter(new() { HasText = $"eef topside {tag}" }).First;
        var weight = page.Locator(".pack-weight");
        await Expect(weight).ToHaveCountAsync(1);
        await ShotsAsync(page, "3-shop");
        await weight.GetByLabel("Weight on the pack").FillAsync("1,85 kg");
        await weight.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(weight.Locator("summary")).ToContainTextAsync("1.85 kg · Change");
        await Expect(beef).ToBeVisibleAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "4-weighed");

        // At the stove: the weight's there, and another side is a tick away and comes back here.
        using var api = await fixture.ApiClientAsync("parent");
        var entry = JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{PlanUi.WeekOf(D(Monday))}", Ct))!["entries"]!.AsArray().First(e => e!["recipeId"]?.GetValue<string>() == roast)!;
        Assert.Equal((1850, "DONENESS_MEDIUM"), (entry["weightGrams"]!.GetValue<int>(), entry["doneness"]!.GetValue<string>()));
        made.Add($"meal-entries/{entry["id"]}");
        await page.GotoAsync(Url($"/recipes/{roast}/prep?entry={entry["id"]}&week={PlanUi.WeekOf(D(Monday))}"));
        await Expect(page.Locator("#kg")).ToHaveValueAsync("1.85");
        await Expect(page.Locator(".start-sheet__in-list")).Not.ToContainTextAsync("Mash");
        await FitsAsync(page);
        await ShotsAsync(page, "5-start");
        await page.GetByRole(AriaRole.Link, new() { Name = "Change what's in it" }).ClickAsync();
        await Chip($"Mash {tag}").ClickAsync();
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/prep?", StringComparison.Ordinal));
        await Expect(page.Locator(".start-sheet__in-list")).ToContainTextAsync($"Mash {tag}", new() { IgnoreCase = true });
        await Expect(page.Locator("#kg")).ToHaveValueAsync("1.85");
        await ShotsAsync(page, "6-start-again");

        // With no weight, it's asked for before any times.
        await page.GotoAsync(Url($"/recipes/{roast}/prep"));
        await Expect(page.Locator("main")).ToContainTextAsync("How heavy is the meat?");
        await Expect(page.Locator("main")).ToContainTextAsync("Enter the weight to see the timeline");
        await ShotsAsync(page, "7-start-no-weight");
    }

    [Theory]
    [InlineData(true, 390)]
    [InlineData(false, 320)]
    [InlineData(true, 1440)]
    public async Task A_favourite_ticks_the_vegetables_and_how_its_done_and_that_goes_back_to_as_usual(bool script, int width)
    {
        var (meal, roast) = await RoastAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: script, width: width, height: 844);
        var plan = Url($"/plan/{PlanUi.WeekOf(D(Monday))}/meal/{meal}?slot=3&date={D(Monday)}");
        ILocator Chip(string text) => page.Locator("label.chip", new() { HasText = text });
        var done = page.Locator(".meal-made__done select");
        var ready = page.Locator(".meal-ways button", new() { HasText = "With beetroot" });
        await page.GotoAsync(plan);
        await Chip("Beetroot").ClickAsync();
        await Chip("Parsnips").ClickAsync();
        await done.SelectOptionAsync(new SelectOptionValue { Label = "Medium" });
        await page.Locator("#meal-keep > summary").ClickAsync();
        await page.FillAsync("#meal-keep-name", "With beetroot");
        await page.Locator("#meal-keep-all").ClickAsync();
        await Expect(ready).ToHaveAttributeAsync("aria-pressed", "true");

        // The next time one press ticks all of it.
        await page.GotoAsync(plan);
        await Expect(ready).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(Chip("Parsnips").Locator("input")).ToBeCheckedAsync();
        await ready.ClickAsync();
        await Expect(ready).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(Chip("Beetroot").Locator("input")).ToBeCheckedAsync();
        await Expect(Chip("Pumpkin").Locator("input")).ToBeCheckedAsync();
        await Expect(Chip("Parsnips").Locator("input")).Not.ToBeCheckedAsync();
        await Expect(done).ToHaveValueAsync($"{roast}:Medium");
        await FitsAsync(page);
        await ShotsAsync(page, "30-pressed");
        if (script)
        {
            // Something else picked, and it isn't the favourite any more.
            await Chip("Parsnips").ClickAsync();
            await Expect(ready).ToHaveAttributeAsync("aria-pressed", "false");
            await Chip("Parsnips").ClickAsync();
            await Expect(ready).ToHaveAttributeAsync("aria-pressed", "true");
        }

        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = $"Plan Sunday roast {tag}", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(u => !u.Contains("/meal/", StringComparison.Ordinal));
        using var api = await fixture.ApiClientAsync("parent");
        async Task<JsonNode> Entry() => JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{PlanUi.WeekOf(D(Monday))}", Ct))!["entries"]!.AsArray().First(e => e!["recipeId"]?.GetValue<string>() == roast)!;
        var entry = await Entry();
        made.Add($"meal-entries/{entry["id"]}");
        Assert.Equal("DONENESS_MEDIUM", entry["doneness"]!.GetValue<string>());

        // It was going to be medium: now it's as usual again.
        await page.GotoAsync(Url($"/plan/{PlanUi.WeekOf(D(Monday))}/chosen/{entry["id"]}"));
        await Expect(done).ToHaveValueAsync($"{roast}:Medium");
        await done.SelectOptionAsync(new SelectOptionValue { Value = $"{roast}:" });
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await page.WaitForURLAsync(u => !u.Contains("/chosen/", StringComparison.Ordinal));
        Assert.Equal("DONENESS_UNSPECIFIED", (await Entry())["doneness"]?.GetValue<string>() ?? "DONENESS_UNSPECIFIED");

        // The meal's page says what's in the favourite, and changing it there keeps the rest.
        await page.GotoAsync(Url($"/meals/{meal}/parts"));
        await Expect(page.Locator("#kinds li")).ToContainTextAsync("(pumpkin, beetroot)");
        await Expect(page.Locator("#kinds li")).ToContainTextAsync("(medium)");
        await page.Locator("#kinds").GetByRole(AriaRole.Link, new() { Name = "With beetroot" }).ClickAsync();
        await Expect(Chip("Beetroot").Locator("input")).ToBeCheckedAsync();
        await Chip("Pumpkin").ClickAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "31-edit");
        await page.Locator("#kind-form .form-actions").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#kinds li")).ToContainTextAsync("(beetroot)");
        await Expect(page.Locator("#kinds li")).ToContainTextAsync("(medium)");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_favourite_is_kept_where_its_chosen_picked_in_one_press_and_changed(bool script)
    {
        var (meal, _) = await RoastAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: script, width: 390, height: 844);
        var plan = Url($"/plan/{PlanUi.WeekOf(D(Monday))}/meal/{meal}?slot=3&date={D(Monday)}");
        ILocator Chip(string text) => page.Locator("label.chip", new() { HasText = text });
        await page.GotoAsync(plan);
        await Chip($"Pepper sauce {tag}").ClickAsync();
        await page.Locator("#meal-keep > summary").ClickAsync();
        await page.Locator("#meal-keep-all").ClickAsync();
        await Expect(page.Locator("#meal-form")).ToContainTextAsync("Say what to call it.");
        await page.FillAsync("#meal-keep-name", "With pepper sauce");
        await page.Locator("#meal-keep-all").ClickAsync();
        var ready = page.Locator(".meal-ways button", new() { HasText = "With pepper sauce" });
        await Expect(ready).ToHaveAttributeAsync("aria-pressed", "true");
        await FitsAsync(page);
        if (script) await ShotsAsync(page, "20-favourite");

        // The next time it's as usual until the favourite is pressed.
        await page.GotoAsync(plan);
        await Expect(Chip($"Pepper sauce {tag}").Locator("input")).Not.ToBeCheckedAsync();
        await Expect(ready).ToHaveAttributeAsync("aria-pressed", "false");
        await ready.ClickAsync();
        await Expect(Chip($"Pepper sauce {tag}").Locator("input")).ToBeCheckedAsync();
        await Expect(Chip($"Beef roast {tag}").Locator("input")).ToBeCheckedAsync();

        // On the meal's page it's changed and taken off.
        await page.GotoAsync(Url($"/meals/{meal}/parts"));
        await Expect(page.Locator("#kinds-title")).ToHaveTextAsync("Favourites");
        if (script) await ShotsAsync(page, "21-meal");
        await page.Locator("#kinds").GetByRole(AriaRole.Link, new() { Name = "With pepper sauce" }).ClickAsync();
        await page.FillAsync("#kind-name", "With mash");
        await Chip($"Mash {tag}").ClickAsync();
        if (script) await ShotsAsync(page, "22-edit");
        await page.Locator("#kind-form .form-actions").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#kinds li")).ToContainTextAsync($"Mash {tag}");
        await page.Locator("#kinds").GetByRole(AriaRole.Link, new() { Name = "With mash" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove With mash" }).ClickAsync();
        await Expect(page.Locator("#kinds li")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_roast_chosen_with_its_sides_is_cooked_ahead()
    {
        var (meal, roast) = await RoastAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        var tuesday = Monday.AddDays(1);
        await page.GotoAsync(Url($"/plan/{PlanUi.WeekOf(D(tuesday))}/meal/{meal}?slot=3&date={D(tuesday)}"));
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { NameRegex = new("^Plan ") }).ClickAsync();
        await page.WaitForURLAsync(u => !u.Contains("/meal/", StringComparison.Ordinal));
        using var api = await fixture.ApiClientAsync("parent");
        var id = JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{PlanUi.WeekOf(D(tuesday))}", Ct))!["entries"]!.AsArray().First(e => e!["recipeId"]?.GetValue<string>() == roast)!["id"]!.GetValue<string>();
        made.Add($"meal-entries/{id}");

        await page.GotoAsync(Url($"/plan/{PlanUi.WeekOf(D(tuesday))}/day/{D(tuesday)}"));
        var ahead = page.Locator($"[data-cook-ahead='{id}']").Locator("visible=true").First;
        await ahead.Locator("summary").ClickAsync();
        await ahead.Locator("select[name=on]").SelectOptionAsync(D(Monday));
        await ahead.GetByRole(AriaRole.Button, new() { NameRegex = new("^Cook .* then$") }).ClickAsync();
        await Expect(page.Locator($"[data-cook-ahead='{id}'] summary", new() { HasText = "Cook ahead" })).ToHaveCountAsync(0);
        await page.GotoAsync(Url($"/plan/{PlanUi.WeekOf(D(tuesday))}/day/{D(tuesday)}"));
        await Expect(ahead.Locator("summary")).ToContainTextAsync("Change when");

        // Weighed at the shop, and changed from the start sheet, it's still cooked on Monday.
        await page.GotoAsync(Url($"/shopping/{PlanUi.WeekOf(D(tuesday))}"));
        await page.Locator($"#weight-{id} input[name=kg]").FillAsync("2");
        await page.Locator($"#weight-{id}").GetByRole(AriaRole.Button).ClickAsync();
        await Expect(page.Locator($"#weight-{id} summary")).ToContainTextAsync("2 kg");
        await page.GotoAsync(Url($"/recipes/{roast}/prep?entry={id}&week={PlanUi.WeekOf(D(tuesday))}"));
        await Expect(page.Locator("#kg")).ToHaveValueAsync("2");
        await ShotsAsync(page, "30-ahead");
        await page.GetByRole(AriaRole.Link, new() { Name = "Change what's in it" }).ClickAsync();
        await page.Locator("#meal-form label.chip", new() { HasText = $"Mash {tag}" }).ClickAsync();
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/prep?", StringComparison.Ordinal));
        await Expect(page.Locator(".start-sheet__in-list")).ToContainTextAsync($"Mash {tag}", new() { IgnoreCase = true });
        var now = JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{PlanUi.WeekOf(D(tuesday))}", Ct))!["entries"]!.AsArray().First(e => e!["id"]!.GetValue<string>() == id)!;
        Assert.Equal(D(Monday), now["cookAhead"]!["date"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_weight_typed_with_no_connection_is_sent_once_its_back()
    {
        var (meal, roast) = await RoastAsync();
        using var api = await fixture.ApiClientAsync("parent");
        var tomorrow = D(DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(1));
        var id = await MakeAsync("meal-entries", new { recipeId = roast, date = tomorrow, slot = "MEAL_SLOT_SUPPER" });
        Assert.NotEmpty(meal);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(Url("/shopping/today"));
        var weight = page.Locator($"#weight-{id}");
        await page.Context.SetOfflineAsync(true);
        await weight.Locator("input[name=kg]").FillAsync("2.1");
        await weight.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(weight.GetByRole(AriaRole.Button)).ToHaveTextAsync("Saved");
        // Typed wrong: again, and the last one is what stays.
        await weight.Locator("input[name=kg]").FillAsync("1.9");
        await weight.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(weight.GetByRole(AriaRole.Button)).ToHaveTextAsync("Saved");
        await ShotsAsync(page, "8-offline");
        await page.Context.SetOfflineAsync(false);

        var grams = 0;
        for (var tries = 0; grams != 1900 && tries < 60; tries++)
        {
            await Task.Delay(250, Ct);
            grams = JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{PlanUi.WeekOf(tomorrow)}", Ct))!["entries"]!.AsArray().First(e => e!["id"]!.GetValue<string>() == id)!["weightGrams"]?.GetValue<int>() ?? 0;
        }

        Assert.Equal(1900, grams);
    }

    [Fact]
    public async Task Kitchen_has_meals_and_the_old_pizzas_address_goes_to_the_pizza_meal()
    {
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(Url("/more"));
        await ShotsAsync(page, "9-kitchen");
        await page.Locator("main a[href='/mise/meals']").ClickAsync();
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Meals");
        var dough = await MakeAsync("recipes", new { title = $"Dough {tag}", servings = 4, bases = 4, baseMm = 300, ingredients = new[] { new { name = "flour", quantity = 500, unit = "g" } }, steps = new[] { "Knead it." } });
        await MakeAsync("saved-meals", new
        {
            name = $"Pizza {tag}", several = new { count = 4, sized = true, sizeMm = 300, writtenMm = 300 },
            parts = new object[] { new { kind = "MEAL_PART_KIND_BASE", shared = true, choices = new[] { new { line = new { meal = new { part = "MEAL_PART_KIND_BASE", recipeId = dough, make = true } }, usual = true } } }, new { kind = "MEAL_PART_KIND_TOPPING", pickMany = true, choices = new[] { new { line = new { name = "mozzarella", quantity = 80, unit = "g" }, usual = true }, new { line = new { name = "corn", quantity = 100, unit = "g" }, usual = false } } } },
        });
        await page.GotoAsync(Url("/pizzas"));
        await Expect(page.Locator("#kinds-title")).ToHaveTextAsync("Saved pizzas");
        await ShotsAsync(page, "10-pizza-meal");
        await page.GotoAsync(Url("/pizzas/new"));
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Add a pizza");
        await ShotsAsync(page, "11-add-pizza");
    }
}
