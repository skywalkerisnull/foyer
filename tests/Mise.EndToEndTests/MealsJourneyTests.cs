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
        await house.Locator(".pizza-card__on > summary").ClickAsync();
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
        await Expect(PlanUi.Panel(page)).ToContainTextAsync("6 pizzas, 9 inches");
        await ShotsAsync(page, "5-day");
    }
}
