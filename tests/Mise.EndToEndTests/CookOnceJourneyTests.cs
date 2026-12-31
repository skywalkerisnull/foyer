using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>The same recipe on two nights is offered as one cook on the plan, and what's for later than the fridge keeps it is frozen as it's plated up (ADR-0013).</summary>
[Collection(E2eCollection.Name)]
public class CookOnceJourneyTests(E2eFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static int week;

    // A fortnight of its own for each test, from a Saturday.
    private static DateOnly FreshWeek() => new DateOnly(2055, 1, 2).AddDays(14 * Interlocked.Increment(ref week));

    private static string Text(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static async Task<string> MadeAsync(HttpClient api, string url, object body)
    {
        var response = await api.PostAsJsonAsync(url, body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>A two step recipe for dinner on each of these days, for 4.</summary>
    private static async Task<(string Title, List<string> Meals)> PlannedAsync(HttpClient api, params DateOnly[] days)
    {
        var title = "Bean stew " + Guid.NewGuid().ToString("N")[..6];
        var recipe = await MadeAsync(api, "mise/v1/recipes", new { title, servings = 4, ingredients = new[] { new { name = "beans", quantity = 400, unit = "g" } }, steps = new[] { "Simmer.", "Serve." } });
        List<string> meals = [];
        foreach (var day in days) meals.Add(await MadeAsync(api, "mise/v1/meal-entries", new { date = Text(day), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 }));
        return (title, meals);
    }

    private static ILocator Offer(IPage page) => page.Locator(".cook-once:visible .cook-once__offer");

    private string Plan(DateOnly saturday) => $"{fixture.BaseUrl}/mise/plan/{Text(saturday)}";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cooked_once_undone_then_no_thanks(bool javaScript)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var saturday = FreshWeek();
        var (monday, wednesday) = (saturday.AddDays(2), saturday.AddDays(4));
        var (title, _) = await PlannedAsync(api, monday, wednesday);
        var page = await fixture.SignInAsync("aubrey", javaScript: javaScript, width: 390, height: 844);
        await page.GotoAsync(Plan(saturday));

        await Expect(Offer(page)).ToContainTextAsync(title);
        await Expect(Offer(page)).ToContainTextAsync("One cook for 8 instead of two.");
        await Offer(page).GetByText("Cook once", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator(".cook-once:visible")).ToHaveCountAsync(0);
        await Expect(PlanUi.Tile(page, Text(wednesday))).ToContainTextAsync("Leftovers");

        // Either night's sheet says so, and puts it back.
        await page.GotoAsync($"{Plan(saturday)}/day/{Text(wednesday)}");
        var said = PlanUi.DayPanel(page).Locator(".cook-once");
        await Expect(said).ToContainTextAsync("Cooked with");
        await said.GetByText("Undo", new() { Exact = true }).ClickAsync();
        await Expect(PlanUi.Tile(page, Text(wednesday))).Not.ToContainTextAsync("Leftovers");
        await page.GotoAsync(Plan(saturday));
        await Offer(page).GetByText("No thanks", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator(".cook-once:visible")).ToHaveCountAsync(0);
        await page.GotoAsync(Plan(saturday));
        await Expect(PlanUi.Tile(page, Text(wednesday))).ToContainTextAsync(title);
        await Expect(page.Locator(".cook-once:visible")).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(320, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(1440, ColorScheme.Light)]
    [InlineData(1440, ColorScheme.Dark)]
    public async Task The_offers_fit(int width, ColorScheme colours)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var saturday = FreshWeek();
        await PlannedAsync(api, saturday.AddDays(1), saturday.AddDays(2));
        await PlannedAsync(api, saturday.AddDays(1), saturday.AddDays(6));
        var page = await fixture.SignInAsync("aubrey", width: width, height: 844, colorScheme: colours);
        await page.GotoAsync(Plan(saturday));

        await Expect(Offer(page)).ToHaveCountAsync(2);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        foreach (var button in await page.Locator(".cook-once:visible button").AllAsync())
        {
            var box = (await button.BoundingBoxAsync())!;
            Assert.True(box.X >= 0 && box.X + box.Width <= width, $"{box.X} + {box.Width} at {width}");
            Assert.True(box.Height >= 32, $"{box.Height} high");
        }

        await PlanUi.ShotAsync(page, $"cook-once-{width}-{colours}");
    }

    [Fact]
    public async Task What_the_fridge_wont_keep_is_frozen_when_the_cook_is_finished()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var saturday = FreshWeek();
        var friday = saturday.AddDays(6);
        var (title, meals) = await PlannedAsync(api, saturday.AddDays(1), friday);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(Plan(saturday));
        await Expect(Offer(page)).ToContainTextAsync("as you plate up");
        await Offer(page).GetByText("Cook once", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator(".cook-once:visible")).ToHaveCountAsync(0);

        var cook = $"{fixture.BaseUrl}/mise/cook/sessions/{await MadeAsync(api, "mise/v1/cook-sessions", new { mealEntryId = meals[0] })}";
        await page.GotoAsync(cook + "?step=1");
        await Expect(page.Locator("#freeze-now")).ToHaveCountAsync(0);
        await page.GotoAsync(cook + "?step=2");
        await Expect(page.Locator("#freeze-now")).ToContainTextAsync($"4 portions of {title} for ");
        await PlanUi.ShotAsync(page, "cook-once-last-step");
        await page.GotoAsync(cook + "/finish");
        await Expect(page.Locator("input[name=freezeLater]")).ToBeCheckedAsync();
        await PlanUi.ShotAsync(page, "cook-once-finish");
        await page.Locator("button#finish").ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == "/mise/cook");

        // Friday's is eaten from the freezer now.
        await page.GotoAsync($"{Plan(saturday)}/day/{Text(friday)}");
        await Expect(PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title })).ToContainTextAsync("reezer");
        await Expect(PlanUi.DayPanel(page).Locator(".cook-once")).ToHaveCountAsync(0);
    }
}
