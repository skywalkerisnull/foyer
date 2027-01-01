using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>
/// A pizza night (ADR-0016) planned, changed, shopped for and cooked, on a phone and a computer, in light and dark, and without script. It's for a
/// Saturday three weeks or so away, so neither the time it is nor another test's meals come into it.
/// </summary>
[Collection(E2eCollection.Name)]
public sealed class PizzaJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private static readonly DateOnly Saturday = DateOnly.ParseExact(PlanUi.WeekOf(PlanUi.Today()), "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(21);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string tag = Guid.NewGuid().ToString("N")[..6];
    private readonly List<string> recipes = [], pizzas = [];

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string Url(string path) => fixture.BaseUrl + "/mise" + path;
    private string DayUrl(DateOnly date) => Url($"/plan/{PlanUi.WeekOf(D(date))}/day/{D(date)}");

    /// <summary>What's planned that fortnight goes, then the doughs and pizzas it was made of.</summary>
    public async ValueTask DisposeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        foreach (var week in new[] { Saturday, Saturday.AddDays(7) })
        {
            var entries = JsonNode.Parse(await api.GetStringAsync($"mise/v1/weeks/{D(week)}", CancellationToken.None))!["entries"]?.AsArray() ?? [];
            // Leftovers before the meal they're of.
            foreach (var entry in entries.OrderByDescending(e => e!["date"]!.GetValue<string>(), StringComparer.Ordinal)) await api.DeleteAsync($"mise/v1/meal-entries/{entry!["id"]}", CancellationToken.None);
        }

        foreach (var id in recipes) await api.DeleteAsync($"mise/v1/recipes/{id}", CancellationToken.None);
        foreach (var id in pizzas) await api.DeleteAsync($"mise/v1/saved-pizzas/{id}", CancellationToken.None);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private static object Fixed(string text, int minutes) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes } };

    /// <summary>A dough for 4 bases of 30 cm, with 3 days in the fridge or none.</summary>
    private async Task<(string Id, string Title)> DoughAsync(HttpClient api, bool waits)
    {
        var title = $"{(waits ? "Slow" : "Quick")} dough {tag}";
        var wait = new { text = "Put the balls in the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 4320, shortestMinutes = 2880, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } };
        object[] method = [Fixed("Mix the flour with water, knead it and divide into {count} balls.", 30), .. waits ? [wait] : Array.Empty<object>(), Fixed("Stretch each ball to {size}.", 20), Fixed("Top and bake each one.", 15)];
        var id = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", new
        {
            title, servings = 4, bases = 4, baseMm = 300, ingredients = new object[] { new { name = $"flour {tag}", quantity = 600.0, unit = "g" }, new { name = $"yeast {tag}", quantity = 4.0, unit = "g" } }, method,
        }, Ct)))["id"]!.GetValue<string>();
        recipes.Add(id);
        return (id, title);
    }

    /// <summary>Two doughs, so there's one to choose, and one pizza kept by name.</summary>
    private async Task<((string Id, string Title) Slow, (string Id, string Title) Quick, string Kept)> HomeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var name = $"House {tag}";
        pizzas.Add((await ReadAsync(await api.PostAsJsonAsync("mise/v1/saved-pizzas", new
        {
            name, toppings = new object[] { new { name = $"passata {tag}", quantity = 80.0, unit = "g" }, new { name = $"mozzarella {tag}", quantity = 100.0, unit = "g" } },
        }, Ct)))["id"]!.GetValue<string>());
        return (await DoughAsync(api, true), await DoughAsync(api, false), name);
    }

    private static async Task ShotsAsync(IPage page, string name)
    {
        foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await AtRestAsync(page);
            await PlanUi.ShotAsync(page, $"pizza-{name}-{page.ViewportSize!.Width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }
    }

    /// <summary>A bar or a sheet on its way in would be caught half there.</summary>
    private static Task AtRestAsync(IPage page) =>
        page.EvaluateAsync("Promise.all(document.getAnimations().filter(a => a.effect.getComputedTiming().endTime < 1e6).map(a => a.finished.catch(() => 0))).then(() => 0)");

    private static async Task FitsAsync(IPage page)
    {
        await AtRestAsync(page);
        Assert.Equal("", await page.EvaluateAsync<string>("""
            [...(document.documentElement.scrollWidth > innerWidth ? ['the page'] : []),
             ...[...document.querySelectorAll('main :is(.btn, .btn-icon, .input, .select), dialog[open] :is(.btn, .btn-icon, .input, .select)')]
                .filter(b => b.checkVisibility() && b.getBoundingClientRect().right > innerWidth).map(b => b.outerHTML.slice(0, 200))].join('\n')
            """));
    }

    /// <summary>Two numbers changed one after the other, with the first answer slow to come: it doesn't undo the second.</summary>
    [Fact]
    public async Task A_slow_answer_doesnt_undo_a_later_one()
    {
        var (slow, _, kept) = await HomeAsync();
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(Url($"/plan/{D(Saturday)}/add?date={D(Saturday)}&slot=3"));
        await PlanUi.Panel(page).Locator("#meal-choices a.add-choice--opens", new() { HasText = "Your dough, and the pizzas" }).ClickAsync();
        await page.SelectOptionAsync("#pizza-dough", slow.Id);
        await page.GetByRole(AriaRole.Button, new() { Name = $"Add {kept}" }).ClickAsync();
        await Expect(page.Locator("#pizza-0-name")).ToHaveValueAsync(kept);
        await page.WaitForFunctionAsync("() => !document.querySelector('.htmx-request')");

        var asked = 0;
        await page.RouteAsync("**/plan/**", async route =>
        {
            if (route.Request.Method == "POST" && Interlocked.Increment(ref asked) == 1) await Task.Delay(1500);
            await route.ContinueAsync();
        });
        await page.FillAsync("#pizza-0-count", "6");
        await page.FillAsync("#pizza-tonight", "4");
        await page.Locator("#pizza-tonight").BlurAsync();
        await page.WaitForTimeoutAsync(4000);
        Assert.Equal(2, asked);
        await Expect(page.Locator("#pizza-left")).ToContainTextAsync("2 pizzas left over");
    }

    [Theory]
    [InlineData(390, 844)]
    [InlineData(1440, 900)]
    public async Task Six_pizzas_on_saturday_have_their_dough_on_wednesday_and_two_reheated_on_tuesday(int width, int height)
    {
        var (slow, _, kept) = await HomeAsync();
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);

        // Before the home keeps a Pizza meal, the add sheet's own row leads to it.
        await page.GotoAsync(Url($"/plan/{D(Saturday)}/add?date={D(Saturday)}&slot=3"));
        var pizza = PlanUi.Panel(page).Locator("#meal-choices a.add-choice--opens", new() { HasText = "Your dough, and the pizzas" });
        await Expect(pizza).ToBeVisibleAsync();
        await ShotsAsync(page, "add");
        await pizza.ClickAsync();
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Pizza for Saturday");

        await page.SelectOptionAsync("#pizza-dough", slow.Id);
        await page.ClickAsync("#pizza-total-more");
        await page.ClickAsync("#pizza-total-more");
        await Expect(page.Locator("#pizza-chosen")).ToHaveTextAsync("0 of 6 chosen");
        await page.GetByRole(AriaRole.Button, new() { Name = $"Add {kept}" }).ClickAsync();
        await Expect(page.Locator("#pizza-0-name")).ToHaveValueAsync(kept);
        await page.FillAsync("#pizza-0-count", "4");
        await page.Locator("#pizza-0-count").BlurAsync();
        await Expect(page.Locator("#pizza-chosen")).ToHaveTextAsync("4 of 6 chosen");
        await page.ClickAsync("#pizza-another");
        await page.FillAsync("#pizza-1-name", $"Ham {tag}");
        await page.FillAsync("#pizza-1-toppings", $"60 g ham {tag}, torn\n100 g mozzarella {tag}");
        await page.FillAsync("#pizza-1-count", "2");
        await page.FillAsync("#pizza-tonight", "4");
        await page.Locator("#pizza-tonight").BlurAsync();
        await Expect(page.Locator("#pizza-chosen")).ToHaveTextAsync("All 6 chosen");
        await Expect(page.Locator("#pizza-left")).ToContainTextAsync("2 pizzas left over");
        await FitsAsync(page);
        await ShotsAsync(page, "page");
        await page.EvaluateAsync("(document.getElementById('main') ?? document.scrollingElement).scrollTo(0, 0)");
        await ShotsAsync(page, "page-top");
        // Side by side on a computer, one under the other on a phone.
        var (make, give) = ((await page.Locator(".pizza-make").BoundingBoxAsync())!, (await page.Locator(".pizza-shares").BoundingBoxAsync())!);
        Assert.Equal(width >= 1000, give.X >= make.X + make.Width);
        var plan = (await page.Locator("#pizza-do").GetByRole(AriaRole.Button, new() { Name = "Plan pizza" }).BoundingBoxAsync())!;
        Assert.Equal(give.Width, plan.Width, 1.0);

        await page.ClickAsync("#pizza-plan-later");
        await page.SelectOptionAsync("#later-0-date", D(Saturday.AddDays(3)));
        await page.SelectOptionAsync("#later-0-which", $"Ham {tag}");
        await Expect(page.Locator("#later-0-count")).ToHaveValueAsync("2");
        await page.Locator("#later-0-date").ScrollIntoViewIfNeededAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "later");
        await page.Locator("#pizza-do").GetByRole(AriaRole.Button, new() { Name = "Plan pizza" }).ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == $"/mise/plan/{D(Saturday)}");
        await Expect(page.Locator("main")).ToContainTextAsync($"{kept} × 4, Ham {tag} × 2");
        if (width >= 1000) await Expect(page.Locator(".board__card", new() { HasText = kept }).GetByRole(AriaRole.Link, new() { Name = "Dough", Exact = true })).ToBeVisibleAsync();
        await ShotsAsync(page, "plan");

        // Three days in the fridge: the dough is Wednesday's, in the week before.
        await page.GotoAsync(DayUrl(Saturday.AddDays(-3)));
        var part = PlanUi.DayPanel(page).Locator(".part");
        await Expect(part).ToContainTextAsync($"Make the dough for the pizza on {Saturday.ToString("ddd d MMM", CultureInfo.GetCultureInfo("en-AU"))}");
        await ShotsAsync(page, "wednesday");

        await page.GotoAsync(DayUrl(Saturday));
        var section = PlanUi.DayPanel(page).Locator(".pizza-section");
        await Expect(section).ToContainTextAsync($"6 pizzas, 30 cm (12\"): 4 that night, 2 for later. Dough: {slow.Title}.");
        await Expect(PlanUi.DayPanel(page).Locator(".chip", new() { HasText = "Pizza" }).First).ToBeVisibleAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "day");
        await page.GotoAsync(DayUrl(Saturday.AddDays(3)));
        await Expect(PlanUi.DayPanel(page).Locator(".planned")).ToContainTextAsync("2 pizzas, reheated");
        await ShotsAsync(page, "tuesday");

        // The dough's things are wanted by Wednesday, and the toppings are on the meal's own list, the cheese of both kinds on one line.
        await page.GotoAsync(Url($"/shopping/{D(Saturday.AddDays(-7))}?view=all"));
        // Flour is usually in the pantry, so it's one to check.
        var flour = page.Locator(".shopping-check__item", new() { HasText = $"flour {tag}" });
        await Expect(flour).ToContainTextAsync("900 g");
        await Expect(flour).ToContainTextAsync("needed by Wed");
        await page.GotoAsync(Url($"/shopping/{D(Saturday)}?view=all"));
        await Expect(page.Locator(".shopping-item", new() { HasText = $"mozzarella {tag}" })).ToContainTextAsync("600 g");
        await ShotsAsync(page, "shopping");
    }

    [Fact]
    public async Task Making_fewer_than_are_planned_is_said_and_the_other_ones_are_planned_from_the_day()
    {
        var (_, quick, kept) = await HomeAsync();
        using var api = await fixture.ApiClientAsync("parent");
        await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries", new
        {
            date = D(Saturday), slot = "MEAL_SLOT_DINNER", recipeId = quick.Id, servings = 4, pizza = new { tonight = 4, pizzas = new[] { new { name = kept, count = 6, toppings = new[] { new { name = $"mozzarella {tag}" } } } } },
        }, Ct));
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(DayUrl(Saturday));
        var section = PlanUi.DayPanel(page).Locator(".pizza-section");
        await section.Locator("summary", new() { HasText = "Plan the other 2" }).ClickAsync();
        await FitsAsync(page);
        await ShotsAsync(page, "other-two");
        await section.Locator("select[name=on]").SelectOptionAsync(D(Saturday.AddDays(2)));
        await section.GetByRole(AriaRole.Button, new() { Name = "Plan leftovers" }).ClickAsync();
        await Expect(PlanUi.DayPanel(page)).ToHaveCountAsync(0);

        await page.GotoAsync(DayUrl(Saturday));
        await section.GetByRole(AriaRole.Link, new() { Name = "Change pizzas" }).ClickAsync();
        await Expect(page.Locator("#pizza-shares")).ToContainTextAsync("Monday: 2 pizzas, reheated");
        await page.FillAsync("#pizza-0-count", "4");
        await page.Locator("#pizza-0-count").BlurAsync();
        await page.ClickAsync("#pizza-make-chosen");
        await Expect(page.Locator("#pizza-total")).ToHaveValueAsync("4");
        await Expect(page.Locator("#pizza-left")).ToContainTextAsync("2 more than you're making");
        await page.Locator("#pizza-do").GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Expect(page.Locator(".alert", new() { HasText = "That's 2 more than you're making: 4 that night and 2 for later, from 4." })).ToBeVisibleAsync();
        await ShotsAsync(page, "short");
    }

    [Fact]
    public async Task It_all_works_as_plain_forms()
    {
        var (slow, _, kept) = await HomeAsync();
        var page = await fixture.SignInAsync("aubrey", javaScript: false, width: 390, height: 844);
        await page.GotoAsync(Url($"/plan/{D(Saturday)}/add?date={D(Saturday)}&slot=3"));
        await page.Locator("#meal-choices a.add-choice--opens", new() { HasText = "Your dough, and the pizzas" }).ClickAsync();
        await page.SelectOptionAsync("#pizza-dough", slow.Id);
        await page.FillAsync("#pizza-total", "3");
        await page.FillAsync("#pizza-tonight", "2");
        await page.GetByRole(AriaRole.Button, new() { Name = $"Add {kept}" }).ClickAsync();
        await Expect(page.Locator("#pizza-chosen")).ToHaveTextAsync("1 of 3 chosen");
        await page.FillAsync("#pizza-0-count", "3");
        await page.ClickAsync("#pizza-plan-later");
        await Expect(page.Locator("#later-0-count")).ToHaveValueAsync("1");
        await FitsAsync(page);
        await PlanUi.ShotAsync(page, "pizza-plain");
        await page.Locator("#pizza-do").GetByRole(AriaRole.Button, new() { Name = "Plan pizza" }).ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == $"/mise/plan/{D(Saturday)}");
        await page.GotoAsync(DayUrl(Saturday.AddDays(1)));
        await Expect(PlanUi.DayPanel(page).Locator(".planned")).ToContainTextAsync("1 pizza, reheated");
        await page.GotoAsync(DayUrl(Saturday));
        await Expect(PlanUi.DayPanel(page).Locator(".pizza-section")).ToContainTextAsync("2 that night, 1 for later");
    }

    [Theory]
    [InlineData(390, 844)]
    [InlineData(1440, 900)]
    public async Task Its_cooked_with_the_toppings_to_get_ready_and_each_pizzas_own_list(int width, int height)
    {
        var (_, quick, kept) = await HomeAsync();
        using var api = await fixture.ApiClientAsync("parent");
        await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries", new
        {
            date = D(Saturday), slot = "MEAL_SLOT_DINNER", recipeId = quick.Id, servings = 4, serveTime = "18:30",
            pizza = new
            {
                sizeMm = 230,
                pizzas = new object[] { new { name = kept, count = 2, toppings = new[] { new { name = $"passata {tag}", quantity = 90.0, unit = "g" } } }, new { name = $"Ham {tag}", count = 1, toppings = new[] { new { name = $"ham {tag}", quantity = 60.0, unit = "g" } } } },
            },
        }, Ct));
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);
        await page.GotoAsync(DayUrl(Saturday));
        await PlanUi.DayPanel(page).GetByRole(AriaRole.Link, new() { Name = "Start cooking" }).ClickAsync();
        var sheet = page.Locator("dialog#start-panel[open]");
        await Expect(sheet.Locator(".pizza-made")).ToContainTextAsync("3 pizzas, 23 cm (9\")");
        await FitsAsync(page);
        await ShotsAsync(page, "start");
        await sheet.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).Last.ClickAsync();
        await page.WaitForURLAsync(u => u.Contains("/mise/cook/sessions/", StringComparison.Ordinal));
        var cook = new Uri(page.Url).GetLeftPart(UriPartial.Path);
        await Expect(page.Locator(".step__text:visible").First).ToContainTextAsync("divide into 3 balls");
        var (topped, ready) = (false, false);

        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 1 of 4");
        for (var step = 2; step <= 4; step++)
        {
            await page.WaitForTimeoutAsync(1000); // the second tap of a double tap on Next is ignored
            await page.Locator("#next:visible, #d-next:visible").ClickAsync();
            await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync($"Step {step} of 4");
            var words = await page.Locator(".step__text:visible").First.InnerTextAsync(); // this step's: the board names the others too
            if (words.Contains("Stretch each ball", StringComparison.Ordinal)) await Expect(page.Locator("main")).ToContainTextAsync("Stretch each ball to 23 cm.");
            if (await page.Locator(".cook-pizzas:visible").CountAsync() > 0)
            {
                // 90 g on a 30 cm pizza is 53 on a 23 cm one.
                await Expect(page.Locator(".cook-pizza", new() { HasText = kept }).Locator("visible=true").First).ToContainTextAsync("53");
                await FitsAsync(page);
                await ShotsAsync(page, "top");
                topped = true;
            }
            else if (words.Contains("Get the toppings ready", StringComparison.Ordinal))
            {
                var ham = page.GetByRole(AriaRole.Checkbox, new() { Name = $"ham {tag}" }).Locator("visible=true").First;
                await ham.ClickAsync();
                await Expect(ham).ToHaveAttributeAsync("aria-checked", "true");
                await FitsAsync(page);
                await ShotsAsync(page, "ready");
                ready = true;
            }
        }

        Assert.True(ready && topped, "both the toppings to get ready and each pizza's list are seen on the way");
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/cook-sessions/{cook[(cook.LastIndexOf('/') + 1)..]}:finish", new { }, Ct));
    }

    [Theory]
    [InlineData(390, 844)]
    [InlineData(1440, 900)]
    public async Task A_dough_is_made_one_in_the_editor_and_pizzas_are_kept_from_the_kitchen(int width, int height)
    {
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);
        await page.GotoAsync(Url("/recipes/new"));
        var title = $"Flat dough {tag}";
        await page.FillAsync("#title", title);
        await StepsUi.FillAsync(page, "Divide into {count} and stretch each to {size}.");
        await page.Locator(".recipe-advanced > summary").ClickAsync();
        await page.FillAsync("#bases", "2");
        await page.FillAsync("#base-size", "25");
        await FitsAsync(page);
        await ShotsAsync(page, "editor");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync(title);
        recipes.Add(new Uri(page.Url).Segments[^1]);
        using var api = await fixture.ApiClientAsync("parent");
        var dough = JsonNode.Parse(await api.GetStringAsync($"mise/v1/recipes/{recipes[^1]}", Ct))!;
        Assert.Equal((2, 250), (dough["bases"]!.GetValue<int>(), dough["baseMm"]!.GetValue<int>()));
        // What it makes goes with the servings shown, as its amounts do: all of it at the 4 it's written for.
        await page.GotoAsync(Url($"/recipes/{recipes[^1]}?servings=4"));
        await Expect(page.Locator("main")).ToContainTextAsync("Makes 2 pizza bases of 25 cm (10\")");
        await Expect(page.Locator(".method")).ToContainTextAsync("Divide into 2 and stretch each to 25 cm.");
        await ShotsAsync(page, "recipe");

        // Saved ones are on their meal's page, which the old address goes to.
        var meal = await api.PostAsJsonAsync("mise/v1/saved-meals", new
        {
            name = $"Pizza {tag}", several = new { count = 4, sized = true, sizeMm = 300, writtenMm = 300 },
            parts = new object[] { new { kind = "MEAL_PART_KIND_BASE", shared = true, choices = new[] { new { line = new { meal = new { part = "MEAL_PART_KIND_BASE", recipeId = recipes[^1], make = true } }, usual = true } } }, new { kind = "MEAL_PART_KIND_TOPPING", pickMany = true, choices = new[] { new { line = new { name = "mozzarella", quantity = 80, unit = "g" }, usual = true }, new { line = new { name = "corn", quantity = 100, unit = "g" }, usual = false } } } },
        }, Ct);
        var mealId = JsonNode.Parse(await meal.Content.ReadAsStringAsync(Ct))!["id"]!.GetValue<string>();
        try
        {
            await page.GotoAsync(Url("/pizzas"));
            await Expect(page.Locator("#kinds-title")).ToHaveTextAsync("Saved pizzas");
            await page.GotoAsync(Url($"/meals/{mealId}/kinds/new"));
            await page.FillAsync("#kind-name", $"Corn {tag}");
            await page.Locator("#kind-form label.chip", new() { HasText = "Corn" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).Locator("visible=true").Last.ClickAsync();
            var row = page.Locator("#kinds li", new() { HasText = $"Corn {tag}" });
            await Expect(row).ToContainTextAsync("mozzarella, corn");
            await ShotsAsync(page, "saved");
            await row.GetByRole(AriaRole.Link).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = $"Remove Corn {tag}" }).ClickAsync();
            await Expect(page.Locator("#kinds-title")).ToHaveTextAsync("Saved pizzas");
            await Expect(row).ToHaveCountAsync(0);
        }
        finally
        {
            await api.DeleteAsync($"mise/v1/saved-meals/{mealId}", CancellationToken.None);
        }
    }
}
