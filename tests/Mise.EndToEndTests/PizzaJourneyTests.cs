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
        object[] method = [Fixed("Mix the flour with water, knead it and divide into balls.", 30), .. waits ? [wait] : Array.Empty<object>(), Fixed("Stretch each ball to {size}.", 20), Fixed("Top and bake each one.", 15)];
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
            await PlanUi.ShotAsync(page, $"pizza-{name}-{page.ViewportSize!.Width}-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }
    }

    private static async Task FitsAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>(
            "document.documentElement.scrollWidth <= innerWidth && [...document.querySelectorAll('main :is(.btn, .btn-icon, .input, .select), dialog[open] :is(.btn, .btn-icon, .input, .select)')].filter(b => b.offsetParent).every(b => b.getBoundingClientRect().right <= innerWidth)"), "something runs off the side");

    [Theory]
    [InlineData(390, 844)]
    [InlineData(1440, 900)]
    public async Task Six_pizzas_on_saturday_have_their_dough_on_wednesday_and_two_reheated_on_tuesday(int width, int height)
    {
        var (slow, _, kept) = await HomeAsync();
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);

        // Beside the other kinds in the add sheet.
        await page.GotoAsync(Url($"/plan/{D(Saturday)}/add?date={D(Saturday)}&slot=3"));
        var pizza = PlanUi.Panel(page).Locator(".kind-picker a", new() { HasText = "Pizza" });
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
        await ShotsAsync(page, "plan");

        // Three days in the fridge: the dough is Wednesday's, in the week before.
        await page.GotoAsync(DayUrl(Saturday.AddDays(-3)));
        var part = PlanUi.DayPanel(page).Locator(".part");
        await Expect(part).ToContainTextAsync("Make the dough for Saturday's pizza");
        await ShotsAsync(page, "wednesday");

        await page.GotoAsync(DayUrl(Saturday));
        var section = PlanUi.DayPanel(page).Locator(".pizza-section");
        await Expect(section).ToContainTextAsync($"6 pizzas, 30 cm (12\"): 4 that night, 2 for later. Dough: {slow.Title}.");
        await FitsAsync(page);
        await ShotsAsync(page, "day");
        await page.GotoAsync(DayUrl(Saturday.AddDays(3)));
        await Expect(PlanUi.DayPanel(page).Locator(".planned")).ToContainTextAsync("2 pizzas, reheated");
        await ShotsAsync(page, "tuesday");

        // The dough's things are wanted by Wednesday, and the toppings are on the meal's own list, the cheese of both kinds on one line.
        await page.GotoAsync(Url($"/shopping/{D(Saturday.AddDays(-7))}?view=all"));
        await Expect(page.Locator(".shopping-item", new() { HasText = $"flour {tag}" })).ToContainTextAsync("900 g");
        await Expect(page.Locator(".shopping-item", new() { HasText = $"flour {tag}" }).Locator(".shopping-item__by")).ToContainTextAsync("Needed by Wed");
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
        await page.Locator(".kind-picker a", new() { HasText = "Pizza" }).ClickAsync();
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

        await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync("Step 1 of 4");
        for (var step = 2; step <= 4; step++)
        {
            await page.WaitForTimeoutAsync(1000); // the second tap of a double tap on Next is ignored
            await page.Locator("#next:visible").ClickAsync();
            await Expect(page.Locator(".step__count:visible")).ToHaveTextAsync($"Step {step} of 4");
            var words = await page.Locator("main").InnerTextAsync();
            if (words.Contains("Stretch each ball", StringComparison.Ordinal)) await Expect(page.Locator("main")).ToContainTextAsync("Stretch each ball to 23 cm.");
            if (await page.Locator(".cook-pizzas:visible").CountAsync() > 0)
            {
                // 90 g on a 30 cm pizza is 53 on a 23 cm one.
                await Expect(page.Locator(".cook-pizza", new() { HasText = kept }).Locator("visible=true").First).ToContainTextAsync("53");
                await FitsAsync(page);
                await ShotsAsync(page, "top");
            }
            else if (words.Contains("Get the toppings ready", StringComparison.Ordinal))
            {
                var ham = page.GetByRole(AriaRole.Checkbox, new() { Name = $"ham {tag}" }).Locator("visible=true").First;
                await ham.ClickAsync();
                await Expect(ham).ToHaveAttributeAsync("aria-checked", "true");
                await FitsAsync(page);
                await ShotsAsync(page, "ready");
            }
        }

        await Expect(page.Locator(".cook-pizzas").First).ToBeAttachedAsync();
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
        await StepsUi.FillAsync(page, "Stretch each ball to {size}.");
        await page.Locator(".recipe-advanced > summary").ClickAsync();
        await page.FillAsync("#bases", "2");
        await page.FillAsync("#base-size", "25");
        await FitsAsync(page);
        await ShotsAsync(page, "editor");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync(title);
        recipes.Add(new Uri(page.Url).Segments[^1]);
        await Expect(page.Locator("main")).ToContainTextAsync("Makes 2 pizza bases of 25 cm (10\")");
        await Expect(page.Locator(".method")).ToContainTextAsync("Stretch each ball to 25 cm.");
        await ShotsAsync(page, "recipe");

        await page.GotoAsync(Url("/more"));
        await page.Locator("main a", new() { HasText = "Pizzas" }).ClickAsync();
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Pizzas");
        await ShotsAsync(page, "saved");
        await page.GetByRole(AriaRole.Link, new() { Name = "Add a pizza" }).ClickAsync();
        await page.FillAsync("#saved-pizza-name", $"Corn {tag}");
        await page.FillAsync("#saved-pizza-toppings", "100 g corn\n80 g mozzarella");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save pizza" }).ClickAsync();
        var row = page.Locator("main li", new() { HasText = $"Corn {tag}" });
        await Expect(row).ToContainTextAsync("corn, mozzarella");
        await row.GetByRole(AriaRole.Link).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = $"Remove Corn {tag}" }).ClickAsync();
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync("Pizzas");
        await Expect(row).ToHaveCountAsync(0);
    }
}
