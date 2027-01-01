using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>
/// Meals made of parts (ADR-0017): the pizza that comes with Mise from the search to the spares reheated in the week, another meal, a meal put together by
/// hand, and all of it without script. On Saturdays five weeks or so away, so neither the time it is nor another test's meals come into it.
/// </summary>
[Collection(E2eCollection.Name)]
public sealed class MealsJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private static readonly DateOnly Saturday = DateOnly.ParseExact(PlanUi.WeekOf(PlanUi.Today()), "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(35);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string tag = Guid.NewGuid().ToString("N")[..6];

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string Url(string path) => fixture.BaseUrl + "/mise" + path;
    private string DayUrl(DateOnly date) => Url($"/plan/{PlanUi.WeekOf(D(date))}/day/{D(date)}");

    /// <summary>What's planned that fortnight goes, and every meal, pizza and recipe these tests keep.</summary>
    public async ValueTask DisposeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        foreach (var week in new[] { Saturday, Saturday.AddDays(7) })
        {
            var entries = JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{D(week)}", CancellationToken.None))!["entries"]?.AsArray() ?? [];
            foreach (var entry in entries.OrderByDescending(e => e!["date"]!.GetValue<string>(), StringComparer.Ordinal)) await api.DeleteAsync($"mise/v1/meal-entries/{entry!["id"]}", CancellationToken.None);
        }

        foreach (var (url, many, name) in new[] { ("saved-meals", "savedMeals", "name"), ("saved-pizzas", "savedPizzas", "name"), ("recipes?pageSize=200", "recipes", "title") })
        {
            string[] ours = ["Pizza", "Tacos", "Burgers", "Steak", "House pizza", "Margherita", "Pepperoni", "Ham and zucchini", "Pesto and bocconcini", "Three-day pizza dough", "Same-day pizza dough", "Basil pesto", "Mashed potatoes", "Roast vegetables", "Air fryer zucchini", "Peppercorn sauce"];
            foreach (var one in JsonNode.Parse(await api.GetStringAsync($"mise/v1/{url}", CancellationToken.None))![many]?.AsArray() ?? [])
            {
                var called = one![name]!.GetValue<string>();
                if (called.Contains(tag, StringComparison.Ordinal) || ours.Contains(called, StringComparer.OrdinalIgnoreCase)) await api.DeleteAsync($"mise/v1/{url.Split('?')[0]}/{one["id"]}", CancellationToken.None);
            }
        }
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private async Task StartWithAsync(params string[] starters)
    {
        using var api = await fixture.ApiClientAsync("parent");
        await ReadAsync(await api.PostAsJsonAsync("mise/v1/starter-meals:add", new { starterIds = starters }, Ct));
    }

    private static async Task ShotsAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is not { Length: > 0 }) return;
        // Tall, so the whole of a long form is in it.
        var (width, height) = (page.ViewportSize!.Width, page.ViewportSize.Height);
        await page.SetViewportSizeAsync(width, width < 1000 ? 2600 : 1700);
        foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await AtRestAsync(page);
            await PlanUi.ShotAsync(page, $"meals-{name}-{page.ViewportSize!.Width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }

        await page.SetViewportSizeAsync(width, height);
    }

    private static Task AtRestAsync(IPage page) =>
        page.EvaluateAsync("Promise.all(document.getAnimations().filter(a => a.effect.getComputedTiming().endTime < 1e6).map(a => a.finished.catch(() => 0))).then(() => 0)");

    private static async Task FitsAsync(IPage page)
    {
        await AtRestAsync(page);
        Assert.Equal("", await page.EvaluateAsync<string>("""
            [...(document.documentElement.scrollWidth > innerWidth ? ['the page'] : []),
             ...[...document.querySelectorAll('main :is(.btn, .btn-icon, .input, .select, .chip), dialog[open] :is(.btn, .btn-icon, .input, .select, .chip)')]
                .filter(b => b.checkVisibility() && b.getBoundingClientRect().right > innerWidth).map(b => b.outerHTML.slice(0, 200))].join('\n')
            """));
    }

    private static ILocator Chip(ILocator within, string name) => within.Locator(".meal-chips .chip", new() { Has = within.Page.Locator($"[data-thing='{name}']") }).Or(within.Locator($".meal-chips .chip[data-thing='{name}']"));

    [Theory]
    [InlineData(390, 844)]
    [InlineData(820, 1180)]
    [InlineData(1440, 900)]
    public async Task Pizza_from_the_search_to_the_spares_in_the_week(int width, int height)
    {
        await StartWithAsync("pizza", "tacos");
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);

        // The meal comes first, above the recipes that are only part of it.
        await page.GotoAsync(Url($"/plan/{D(Saturday)}/add?date={D(Saturday)}&slot=3"));
        await page.FillAsync("#add-q", "pizza");
        await Expect(page.Locator("#meal-choices .add-choice", new() { HasText = "Tacos" })).ToHaveCountAsync(0);
        var first = page.Locator("#meal-choices .add-choice").First;
        await Expect(first.Locator(".row__title")).ToHaveTextAsync("Pizza");
        await Expect(page.Locator("#meal-choices .add-choice", new() { HasText = "Three-day pizza dough" })).ToContainTextAsync("part of Pizza");
        await Expect(page.Locator(".kind-picker")).Not.ToContainTextAsync("Pizza");
        await FitsAsync(page);
        await ShotsAsync(page, "1-search");

        // Its parts, the usual ticked: six house pizzas on the three-day dough.
        await first.ClickAsync();
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Pizza for Saturday");
        await Expect(page.Locator("#meal-chosen")).ToHaveTextAsync("All 6 chosen");
        await Expect(page.Locator(".meal-start")).ToContainTextAsync("Three-day pizza dough: start it on Wednesday");
        await FitsAsync(page);
        await ShotsAsync(page, "2-open");

        await page.FillAsync("#meal-0-count", "3");
        await page.Locator("#meal-0-count").BlurAsync();
        await Expect(page.Locator("#meal-chosen")).ToHaveTextAsync("3 of 6 chosen");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Margherita" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Pesto and bocconcini" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Pesto and bocconcini" }).ClickAsync();
        await Expect(page.Locator("#meal-chosen")).ToHaveTextAsync("All 6 chosen");

        // The house pizza with mushrooms and a little less ham, and something of their own.
        var house = page.Locator(".meal-card").First;
        await house.Locator("summary", new() { HasText = "Change toppings" }).ClickAsync();
        await house.Locator("label.chip[data-thing='mushrooms']").ClickAsync();
        await Expect(page.Locator("#meal-0-line")).ToContainTextAsync("mushrooms");
        await house.Locator(".meal-amounts > summary").ClickAsync();
        await house.GetByRole(AriaRole.Group, new() { Name = "How much ham" }).GetByRole(AriaRole.Button, new() { Name = "A little" }).ClickAsync();
        await Expect(house.Locator("label.chip[data-thing='ham']")).ToContainTextAsync("20 g");
        await house.Locator("#else-0").FillAsync("20 g capers");
        await house.Locator("#else-0-add").ClickAsync();
        await Expect(house.Locator("label.chip[data-thing='capers']")).ToBeVisibleAsync();
        await ShotsAsync(page, "3-house");
        await FitsAsync(page);

        // Two are for the week.
        await Expect(page.Locator("#else-all")).ToHaveCountAsync(0);
        await page.FillAsync("#meal-tonight", "4");
        await page.Locator("#meal-tonight").BlurAsync();
        await Expect(page.Locator("#meal-left")).ToContainTextAsync("2 pizzas left over");
        await page.ClickAsync("#meal-plan-later");
        await page.SelectOptionAsync("#later-0-date", D(Saturday.AddDays(3)));
        await page.SelectOptionAsync("#later-0-which", "House pizza");
        await ShotsAsync(page, "4-later");
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = "Plan pizza" }).ClickAsync();
        await page.WaitForURLAsync(u => u.EndsWith($"/plan/{PlanUi.WeekOf(D(Saturday))}", StringComparison.Ordinal));

        await page.GotoAsync(DayUrl(Saturday));
        await Expect(PlanUi.Panel(page)).ToContainTextAsync("6 pizzas, 23 cm (9\"): 4 that night, 2 for later");
        await ShotsAsync(page, "5-day");

        // The dough is on Wednesday's plan, and the shopping has one line for the mozzarella of all six.
        await page.GotoAsync(Url($"/plan/{PlanUi.WeekOf(D(Saturday.AddDays(-3)))}/day/{D(Saturday.AddDays(-3))}"));
        await Expect(page.Locator("main")).ToContainTextAsync("Make the dough for Saturday's pizza");
        await page.GotoAsync(Url($"/shopping/{PlanUi.WeekOf(D(Saturday))}"));
        await Expect(page.Locator("#shopping-items .shopping-item", new() { HasText = "mozzarella" })).ToHaveCountAsync(1);
        await Expect(page.Locator("#shopping-items .shopping-item", new() { HasText = "capers" })).ToHaveCountAsync(1);
        await ShotsAsync(page, "6-shopping");

        // And what's spare is Tuesday's.
        await page.GotoAsync(DayUrl(Saturday.AddDays(3)));
        await Expect(PlanUi.DayPanel(page)).ToContainTextAsync("reheated");
    }

    /// <summary>Topped with only what's baked, and finished with the rest once it's out (the day's own dough, so it can be walked through).</summary>
    [Theory]
    [InlineData(390, 844)]
    [InlineData(1440, 900)]
    public async Task Basil_goes_on_out_of_the_oven(int width, int height)
    {
        await StartWithAsync("pizza");
        using var api = await fixture.ApiClientAsync("parent");
        var meal = JsonNode.Parse(await api.GetStringAsync("mise/v1/saved-meals", Ct))!["savedMeals"]!.AsArray().Single(m => m!["name"]!.GetValue<string>() == "Pizza")!;
        var dough = meal["parts"]![0]!["choices"]!.AsArray().Select(c => c!["line"]!).Single(l => l["name"]!.GetValue<string>() == "Same-day pizza dough");
        await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries:planSaved", new
        {
            savedMealId = meal["id"]!.GetValue<string>(), date = D(Saturday), slot = "MEAL_SLOT_DINNER", servings = 4,
            chosen = new
            {
                lines = new[] { dough.DeepClone() },
                several = new { sizeMm = 229, pizzas = meal["kinds"]!.AsArray().Where(k => k!["name"]!.GetValue<string>() is "House pizza" or "Pepperoni").Select(k => new { name = k!["name"]!.GetValue<string>(), count = 3, writtenMm = k["writtenMm"]!.GetValue<int>(), toppings = k["toppings"]!.DeepClone() }) },
            },
        }, Ct));
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);
        await page.GotoAsync(DayUrl(Saturday));
        await PlanUi.DayPanel(page).GetByRole(AriaRole.Link, new() { Name = "Start cooking" }).ClickAsync();
        var sheet = page.Locator("dialog#start-panel[open]");
        await sheet.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last.ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/mise/cook/sessions/", StringComparison.Ordinal));
        var cook = new Uri(page.Url).GetLeftPart(UriPartial.Path);
        var (topped, after) = (false, false);
        for (var step = 1; step < 30 && !after; step++)
        {
            var words = await page.Locator(".step__text:visible").First.InnerTextAsync();
            var each = page.Locator(".cook-pizzas:visible").First;
            if (words.StartsWith("Out of the oven", StringComparison.Ordinal))
            {
                await Expect(each.Locator(".cook-pizza")).ToHaveCountAsync(1);
                await Expect(each.Locator(".cook-pizza", new() { HasText = "House pizza" })).ToContainTextAsync("basil leaves");
                await FitsAsync(page);
                await ShotsAsync(page, "8-after");
                after = true;
                continue;
            }

            if (await each.CountAsync() > 0)
            {
                await Expect(each.Locator(".cook-pizza")).ToHaveCountAsync(2);
                await Expect(each).Not.ToContainTextAsync("basil");
                await FitsAsync(page);
                await ShotsAsync(page, "7-top");
                topped = true;
            }

            await page.WaitForTimeoutAsync(1000); // the second tap of a double tap on Next is ignored
            await page.Locator("#next:visible, #d-next:visible").ClickAsync();
            await Expect(page.Locator(".step__count:visible")).ToContainTextAsync($"Step {step + 1} of");
        }

        Assert.True(topped && after, "what goes on before the oven and after it are both seen on the way");
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/cook-sessions/{cook[(cook.LastIndexOf('/') + 1)..]}:finish", new { }, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tacos_are_chosen_planned_and_changed(bool script)
    {
        await StartWithAsync("tacos");
        var page = await fixture.SignInAsync("aubrey", javaScript: script, width: 390, height: 844);
        await page.GotoAsync(Url($"/plan/{D(Saturday)}/add?date={D(Saturday)}&slot=3&kind=recipe&q=taco"));
        await page.Locator("#meal-choices a.add-choice--opens", new() { HasText = "Tacos" }).ClickAsync();
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Tacos for Saturday");
        await page.Locator("label.chip[data-thing='canned black beans']").ClickAsync();
        await page.FillAsync("#else-all", "20 g pickled onion");
        await page.ClickAsync("#else-all-add");
        await Expect(page.Locator("label.chip[data-thing='pickled onion']")).ToBeVisibleAsync();
        await Expect(page.Locator("label.chip[data-thing='canned black beans'] input")).ToBeCheckedAsync();
        await FitsAsync(page);
        if (script) await ShotsAsync(page, "9-tacos");
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = "Plan tacos" }).ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/mise/plan/", StringComparison.Ordinal) && !u.Contains("/meal/", StringComparison.Ordinal));

        await page.GotoAsync(DayUrl(Saturday));
        var inIt = page.Locator("[data-chosen]").Locator("visible=true").First;
        await Expect(inIt).ToContainTextAsync("black beans");
        await Expect(inIt).ToContainTextAsync("ickled onion");
        await Expect(PlanUi.DayPanel(page)).ToContainTextAsync("No recipe");
        if (script) await ShotsAsync(page, "10-tacos-day");
        await inIt.GetByRole(AriaRole.Link, new() { Name = "Change what's in it" }).ClickAsync();
        await page.Locator("label.chip[data-thing='canned black beans']").ClickAsync();
        await page.Locator("#meal-do").GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await page.WaitForURLAsync(u => !u.Contains("/chosen/", StringComparison.Ordinal));
        await page.GotoAsync(Url($"/shopping/{PlanUi.WeekOf(D(Saturday))}"));
        await Expect(page.Locator("#shopping-items")).ToContainTextAsync("ickled onion");
        await Expect(page.Locator("#shopping-items")).Not.ToContainTextAsync("black beans");
    }

    [Theory]
    [InlineData(390, 844)]
    [InlineData(1440, 900)]
    public async Task A_meal_is_put_together_by_hand(int width, int height)
    {
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);
        await page.GotoAsync(Url("/meals/parts"));
        await page.FillAsync("#mp-name", $"Toast night {tag}");
        foreach (var (kind, lines, n) in new[] { ("Bread or wrap", "2 slices sourdough\n1 bagel", 0), ("Topping", "40 g ricotta\n1 fig, sliced\n10 g honey", 1) })
        {
            await page.SelectOptionAsync("#mp-new-kind", new SelectOptionValue { Label = kind });
            await page.ClickAsync("#mp-new");
            await page.FillAsync($"#mp-{n}-new", lines);
            await page.ClickAsync($"#mp-{n}-add");
            await Expect(page.Locator($"#mp-{n}-1-text")).ToBeVisibleAsync();
        }

        await FitsAsync(page);
        await ShotsAsync(page, "11-parts");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save meal" }).Last.ClickAsync();
        await page.WaitForURLAsync(u => u.EndsWith("/mise/meals", StringComparison.Ordinal));
        var row = page.Locator("main li.row", new() { HasText = $"Toast night {tag}" });
        await Expect(row).ToContainTextAsync("Bread or wrap and topping");
        await ShotsAsync(page, "12-meals");
        await row.GetByRole(AriaRole.Link, new() { Name = $"Plan Toast night {tag}" }).ClickAsync();
        await Expect(page.Locator("label.chip[data-thing='sourdough'] input")).ToBeCheckedAsync();
    }

    [Fact]
    public async Task Starters_are_ticked_and_meals_that_are_nearly_the_same_are_joined()
    {
        using var api = await fixture.ApiClientAsync("parent");
        foreach (var sauce in new[] { "Gravy", "Mint sauce" })
            await ReadAsync(await api.PostAsJsonAsync("mise/v1/saved-meals", new { name = $"Roast {tag} {sauce}", dishes = new[] { new { title = $"Roast {tag}", course = "COURSE_MAIN" }, new { title = sauce, course = "COURSE_SAUCE" } } }, Ct));
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(Url("/meals"));
        await page.Locator(".alert", new() { HasText = tag }).GetByRole(AriaRole.Link, new() { Name = "See them as one meal" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Choose: Gravy, Mint sauce");
        await ShotsAsync(page, "13-join");
        await page.FillAsync("#join-name", $"Roast {tag}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Join them" }).ClickAsync();
        await Expect(page.Locator("main li.row", new() { HasText = tag })).ToHaveCountAsync(1);

        await page.GotoAsync(Url("/meals/starters"));
        await ShotsAsync(page, "14-starters");
        await page.Locator("label", new() { HasText = "Burgers" }).First.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add to our meals" }).ClickAsync();
        await Expect(page.Locator("main li.row", new() { HasText = "Burgers" })).ToHaveCountAsync(1);

        // Found by searching the recipes too, above them.
        await page.GotoAsync(Url("/recipes?q=burger"));
        await Expect(page.Locator("#results .row__title").First).ToHaveTextAsync("Burgers");
    }

    [Fact]
    public async Task A_recipe_says_what_its_part_of()
    {
        await StartWithAsync("pizza", "tacos");
        using var api = await fixture.ApiClientAsync("parent");
        var id = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", new { title = "Tomato salsa", tags = new[] { tag }, servings = 4, ingredients = new[] { new { name = "tomatoes", quantity = 4 } }, steps = new[] { "Chop it all." } }, Ct)))["id"]!.GetValue<string>();
        try
        {
            var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
            await page.GotoAsync(Url($"/recipes/{id}"));
            await Expect(page.Locator("#part-of")).ToContainTextAsync("Tacos has tomato salsa. Is this how you make it?");
            await ShotsAsync(page, "15-offer");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add to Tacos" }).ClickAsync();
            await Expect(page.Locator("#part-of")).ToContainTextAsync("Part of Tacos.");
            await page.GetByRole(AriaRole.Link, new() { Name = "Plan as Tacos" }).ClickAsync();
            await Expect(page.Locator("label.chip[data-thing='Tomato salsa'] input")).ToBeCheckedAsync();
        }
        finally
        {
            await api.DeleteAsync($"mise/v1/recipes/{id}", CancellationToken.None);
        }
    }
}
