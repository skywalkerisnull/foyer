using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>A meal its leftovers come from is removed with them or not at all, and why a change was refused is where the person is looking.</summary>
[Collection(E2eCollection.Name)]
public class RemoveJourneyTests(E2eFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int weekOffset;

    private static DateOnly FreshWeek() => DateOnly.Parse(PlanUi.WeekOf("2093-01-07")).AddDays(7 * Interlocked.Increment(ref weekOffset));

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static string Tag() => Guid.NewGuid().ToString("N")[..6];

    private static ILocator Panel(IPage page) => page.Locator("dialog[open]#remove-panel");

    private static async Task<string> MadeAsync(HttpClient api, string url, object body)
    {
        var response = await api.PostAsJsonAsync(url, body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!["id"]!.GetValue<string>();
    }

    /// <summary>A roast on the week's Sunday, and its leftovers on as many of the days after.</summary>
    private static async Task<(string Title, string Id)> RoastAsync(HttpClient api, DateOnly week, int leftovers)
    {
        var title = $"Roast {Tag()}";
        var recipe = await MadeAsync(api, "mise/v1/recipes", new { title, servings = 4 });
        var id = await MadeAsync(api, "mise/v1/meal-entries", new { date = D(week.AddDays(1)), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 });
        for (var n = 0; n < leftovers; n++)
            await MadeAsync(api, "mise/v1/meal-entries", new { date = D(week.AddDays(4 + n)), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = id, servings = 2 });
        return (title, id);
    }

    /// <summary>It has the focus, so it's read out, and all of it is on the screen.</summary>
    private static async Task SeenAsync(IPage page, ILocator why)
    {
        await Expect(why).ToBeFocusedAsync();
        await Expect(why).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.Equal("alert", await why.GetAttributeAsync("role"));
    }

    [Theory]
    [InlineData(390, 844, ColorScheme.Light)]
    [InlineData(390, 844, ColorScheme.Dark)]
    [InlineData(1440, 900, ColorScheme.Light)]
    [InlineData(1440, 900, ColorScheme.Dark)]
    public async Task Remove_says_which_days_are_its_leftovers_and_takes_them_all_or_none(int width, int height, ColorScheme scheme)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var week = FreshWeek();
        var (title, _) = await RoastAsync(api, week, width == 390 ? 1 : 2);
        var page = await fixture.SignInAsync("aubrey", width: width, height: height);
        await page.EmulateMediaAsync(new() { ColorScheme = scheme, ReducedMotion = ReducedMotion.Reduce });
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{D(week)}");

        async Task RemoveAsync()
        {
            if (width == 390)
            {
                await PlanUi.Tile(page, D(week.AddDays(1))).ClickAsync();
                await PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title }).First.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).ClickAsync();
                return;
            }

            var card = page.Locator($".board__card", new() { HasText = title }).First;
            await card.Locator("summary, [aria-haspopup]").First.ClickAsync();
            await card.GetByText("Remove", new() { Exact = true }).ClickAsync();
        }

        await RemoveAsync();
        var panel = Panel(page);
        await Expect(panel.Locator("h2")).ToHaveTextAsync($"Remove {title}?");
        Assert.True(await panel.EvaluateAsync<bool>("d => d.matches(':modal')"));
        await Expect(panel).ToContainTextAsync(width == 390 ? "Wednesday's dinner is its leftovers." : "Wednesday's dinner and Thursday's dinner are its leftovers.");
        await page.WaitForFunctionAsync("() => document.getAnimations().every(a => a.playState !== 'running')");
        await PlanUi.ShotAsync(page, $"remove-{width}-{scheme}".ToLowerInvariant());

        await panel.GetByRole(AriaRole.Button, new() { Name = "Keep them" }).ClickAsync();
        await Expect(panel).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await RemoveAsync();
        await panel.GetByRole(AriaRole.Button, new() { Name = width == 390 ? "Remove both" : "Remove all 3" }).ClickAsync();

        await Expect(panel).ToHaveCountAsync(0);
        await Expect(page.Locator("#plan .plan-phone, #plan .board").GetByText(title)).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.Locator("#plan .tile, #plan .board__card", new() { HasText = title })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Remove_both_works_without_javascript()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var week = FreshWeek();
        var (title, id) = await RoastAsync(api, week, 1);
        var page = await fixture.SignInAsync("aubrey-nojs", javaScript: false, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{D(week)}/day/{D(week.AddDays(1))}");
        await PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title }).GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).ClickAsync();
        await Expect(Panel(page).Locator("h2")).ToHaveTextAsync($"Remove {title}?");
        await Expect(Panel(page).Locator("h2")).ToBeInViewportAsync();
        await PlanUi.ShotAsync(page, "remove-nojs");

        // Another day is planned from it meanwhile: that's said before it goes too.
        await MadeAsync(api, "mise/v1/meal-entries", new { date = D(week.AddDays(5)), slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = id, servings = 1 });
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "Remove both" }).ClickAsync();
        await Expect(Panel(page).Locator(".alert--warn")).ToContainTextAsync("More leftovers were planned from it since.");
        // As one kept offline is told it: nothing was done yet.
        Assert.Contains("&error=More", page.Url);
        await Panel(page).GetByRole(AriaRole.Button, new() { Name = "Remove all 3" }).ClickAsync();

        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == $"/mise/plan/{D(week)}");
        await Expect(page.Locator("#plan .tile", new() { HasText = title })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Skipping_it_takes_its_leftovers_off_the_plan()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var week = FreshWeek();
        var (title, _) = await RoastAsync(api, week, 1);
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{D(week)}/day/{D(week.AddDays(1))}");
        await PlanUi.DayPanel(page).GetByRole(AriaRole.Link, new() { Name = "Didn't happen", Exact = true }).ClickAsync();
        var panel = page.Locator("dialog[open]#didnt-happen-panel");
        await panel.Locator("label", new() { HasText = "Skip it" }).ClickAsync();
        await Expect(panel.Locator(".alert--warn")).ToHaveTextAsync("Wednesday's dinner is its leftovers. That comes off the plan too.");
        await PlanUi.ShotAsync(page, "skip-with-leftovers");
        await panel.GetByRole(AriaRole.Button, new() { Name = "Skip it and remove its leftovers" }).ClickAsync();

        await Expect(panel).ToHaveCountAsync(0);
        await Expect(page.Locator("#plan .tile", new() { HasText = "Leftovers: " + title })).ToHaveCountAsync(0);
    }

    /// <summary>Somebody else took it off the plan while this phone still showed it.</summary>
    [Theory]
    [InlineData(390, 844, true)]
    [InlineData(390, 844, false)]
    [InlineData(1440, 900, true)]
    public async Task Why_a_press_was_refused_is_seen(int width, int height, bool scripts)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var week = FreshWeek();
        var (title, id) = await RoastAsync(api, week, 0);
        // The rest of the week, so the page is long.
        for (var n = 2; n < 7; n++) await MadeAsync(api, "mise/v1/meal-entries", new { date = D(week.AddDays(n)), slot = "MEAL_SLOT_DINNER", kind = "MEAL_KIND_NOTE", note = "Toast" });
        var page = await fixture.SignInAsync(scripts ? "aubrey" : "aubrey-nojs", javaScript: scripts, width: width, height: height);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{D(week)}{(scripts ? "" : "/day/" + D(week.AddDays(1)))}");
        var gone = page.Locator("#plan .alert--error", new() { HasText = "That's no longer there" });
        if (width == 1440)
        {
            (await api.DeleteAsync($"mise/v1/meal-entries/{id}", Ct)).EnsureSuccessStatusCode();
            await page.Locator(".board__card", new() { HasText = title }).DragToAsync(page.Locator($".board__cell[data-date='{D(week.AddDays(5))}'][data-slot='3']"));
        }
        else
        {
            if (scripts)
            {
                await page.EvaluateAsync("() => scrollTo(0, document.body.scrollHeight)");
                await PlanUi.Tile(page, D(week.AddDays(1))).ClickAsync();
            }

            var press = PlanUi.DayPanel(page).GetByRole(AriaRole.Button, new() { Name = "Cooked", Exact = true });
            await Expect(press).ToBeVisibleAsync();
            (await api.DeleteAsync($"mise/v1/meal-entries/{id}", Ct)).EnsureSuccessStatusCode();
            await press.ClickAsync();
        }

        if (scripts) await SeenAsync(page, gone);
        else await Expect(gone).ToBeInViewportAsync(new() { Ratio = 1 });
        await PlanUi.ShotAsync(page, $"refused-{width}-{(scripts ? "js" : "nojs")}");
    }

    [Fact]
    public async Task Why_a_freezer_change_was_refused_is_seen_from_the_bottom_of_the_list()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var tag = Tag();
        var last = "";
        for (var n = 0; n < 12; n++) last = await MadeAsync(api, "mise/v1/freezer-batches", new { name = $"Zz soup {tag} {n:00}", portions = 4 });
        var page = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        var more = page.Locator($"form[action='/mise/freezer/{last}/adjust'] button").Last;
        await more.ScrollIntoViewIfNeededAsync();
        (await api.DeleteAsync($"mise/v1/freezer-batches/{last}", Ct)).EnsureSuccessStatusCode();
        await more.ClickAsync();

        await SeenAsync(page, page.Locator("#freezer-list .alert--error"));
    }
}
