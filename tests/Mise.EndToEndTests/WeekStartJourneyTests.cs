using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Playwright;
using Mise.Server.Web;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>A home of its own, since every other test's weeks start on a Saturday. Alone, so no more than one home's containers and browser run at once.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WeekStartCollection : ICollectionFixture<E2eFixture>
{
    public const string Name = "week-start";
}

/// <summary>Starting weeks on another day (the page the setting leads to), and what a phone kept from before.</summary>
[Collection(WeekStartCollection.Name)]
public sealed class WeekStartJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private readonly List<string> planned = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd");

    /// <summary>This week as it is while weeks start on Saturday. A list begun in it becomes the one two days later when they start on Monday.</summary>
    private static DateOnly Saturday => DateOnly.ParseExact(PlanUi.WeekOf(PlanUi.Today()), "yyyy-MM-dd");

    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd");

    // Whatever happened, the next test starts with Saturday and no meals.
    public async ValueTask DisposeAsync()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var now = await ReadAsync(await api.GetAsync("mise/v1/week-start", CancellationToken.None));
        if (now["starts"]!.GetValue<string>() != "Saturday")
        {
            var seen = await ReadAsync(await api.GetAsync("mise/v1/week-start/Saturday", CancellationToken.None));
            var begun = (seen["begun"]?.AsArray() ?? []).Select(b => b!["weekStart"]!.GetValue<string>());
            await ReadAsync(await api.PostAsJsonAsync("mise/v1/week-start", new { starts = "Saturday", number = seen["number"]!.GetValue<int>(), begun }, CancellationToken.None));
        }

        foreach (var meal in planned) (await api.DeleteAsync("mise/v1/meal-entries/" + meal, CancellationToken.None)).EnsureSuccessStatusCode();
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    /// <summary>Dinner tonight, with its onion ticked.</summary>
    private async Task<(string Title, string Mince, string Onion)> PlanTonightAsync(HttpClient api)
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (title, mince, onion) = ($"Week pie {tag}", $"mince{tag}", $"onion{tag}");
        await PlanAsync(api, Today, title, mince, onion);
        var list = $"mise/v1/weeks/{Text(Saturday)}/shopping-list";
        var key = (await ReadAsync(await api.GetAsync(list, Ct)))["items"]!.AsArray().Single(i => i!["name"]!.GetValue<string>() == onion)!["key"]!.GetValue<string>();
        await ReadAsync(await api.PostAsJsonAsync(list + ":check", new { key, @checked = true }, Ct));
        return (title, mince, onion);
    }

    private static async Task MarkShoppedAsync(HttpClient api, DateOnly week, bool shopped) =>
        await ReadAsync(await api.PostAsJsonAsync($"mise/v1/weeks/{Text(week)}/shopping-list:shopped", new { shopped }, Ct));

    private async Task PlanAsync(HttpClient api, DateOnly date, string title, params string[] ingredients)
    {
        var recipeId = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes",
            new { title, servings = 4, ingredients = ingredients.Select(name => new { name, quantity = 2.0 }), steps = new[] { "Cook it." } }, Ct)))["id"]!.GetValue<string>();
        planned.Add((await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries",
            new { date = Text(date), slot = "MEAL_SLOT_DINNER", recipeId, servings = 4 }, Ct)))["id"]!.GetValue<string>());
    }

    private async Task PreviewAsync(IPage page, string day)
    {
        await page.GotoAsync(fixture.BaseUrl + "/mise/week");
        await page.Locator("#starts").SelectOptionAsync(day);
        await page.Locator("#week-choose button").ClickAsync();
        await page.WaitForURLAsync(u => u.EndsWith("/mise/week?starts=" + day, StringComparison.Ordinal));
        await Expect(page.Locator("#starts")).ToHaveValueAsync(day);
    }

    private async Task ChangeAsync(IPage page, string day)
    {
        await PreviewAsync(page, day);
        await page.GetByRole(AriaRole.Button, new() { Name = "Change to " + day }).ClickAsync();
        await Expect(page.Locator("#week-changed")).ToContainTextAsync($"Your weeks start on {day} now.");
    }

    private static ILocator Item(IPage page, string name) => page.Locator("#shopping-items .shopping-item", new() { HasText = name });

    // By the board, which has all seven days and is in the page at any width: a phone's tiles leave out today.
    private static Task WeekEndsAsync(IPage page, DateOnly start) => Expect(page.Locator(".board [data-date]").Last).ToHaveAttributeAsync("data-date", Text(start.AddDays(6)));

    /// <summary>As it is in light and in dark: nothing runs off the side, and a picture of each.</summary>
    private static async Task LooksRightAsync(IPage page, string name)
    {
        var width = page.ViewportSize!.Width;
        var grounds = new List<string>();
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            var wide = await page.EvaluateAsync<int>("Math.max(document.documentElement.scrollWidth, document.querySelector('main').scrollWidth)");
            Assert.True(wide <= width, $"{name} scrolls sideways at {width}: {wide}px wide");
            grounds.Add(await page.EvaluateAsync<string>("getComputedStyle(document.body).backgroundColor"));
            await PlanUi.ShotAsync(page, $"week-{name}-{width}{scheme}");
        }

        Assert.NotEqual(grounds[0], grounds[1]);
    }

    [Theory]
    [InlineData(true, 390)]
    [InlineData(true, 1280)]
    [InlineData(false, 390)]
    [InlineData(false, 1280)]
    public async Task Weeks_are_started_on_monday_from_the_settings_and_put_back(bool javaScript, int width)
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (title, _, onion) = await PlanTonightAsync(api);
        await MarkShoppedAsync(api, Saturday, true); // a mark is the week's, so its list is kept whole
        await PlanAsync(api, Saturday.AddDays(11), title + " again", "rice"); // next Wednesday's list hasn't been begun
        var (monday, thisMonday) = (Saturday.AddDays(2), Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7)));
        var page = await fixture.SignInAsync("aubrey", javaScript, width, 844);
        var shot = javaScript ? "" : "-plain";

        await page.GotoAsync(fixture.BaseUrl + "/settings/apps/mise");
        var setting = page.Locator("[id='mise.week_starts']");
        if (!await setting.IsVisibleAsync()) await page.Locator("details.group", new() { Has = setting }).Locator("summary").First.ClickAsync();
        await Expect(setting).ToContainTextAsync("Saturday");
        await setting.GetByRole(AriaRole.Link, new() { Name = "Change meal plan weeks start on" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Meal plan weeks start on");
        await Expect(page.Locator("#starts")).ToHaveValueAsync("Saturday");
        await Expect(page.Locator("#week-change")).ToHaveCountAsync(0);

        // The day they already start on is only told so.
        await page.Locator("#week-choose button").ClickAsync();
        await Expect(page.Locator("#week-refused")).ToContainTextAsync("Your weeks already start on Saturday.");
        await Expect(page.Locator("#week-change")).ToHaveCountAsync(0);

        // What it would do, before anything is done.
        await PreviewAsync(page, "Monday");
        var what = page.Locator("#week-change li");
        await Expect(what.First).ToHaveTextAsync("Your week will be Monday to Sunday.");
        var begun = what.Filter(new() { HasText = "has been begun, so it keeps its meals" });
        await Expect(begun).ToContainTextAsync($"The list for {PlanView.WeekRange(Saturday)} ");
        await Expect(begun).ToContainTextAsync(", with its \u201cshopped\u201d mark.");
        await Expect(begun).ToContainTextAsync($"It becomes {PlanView.WeekRange(monday)}.");
        // This home's weeks may have started on Monday in the test before this one, and then it's going back.
        await Expect(what.Filter(new() { HasTextRegex = new(@"1 planned meal goes (to the list for the week|back to the list it was on, or to the week) of its date\.") })).ToHaveCountAsync(1);
        await Expect(what.Last).ToHaveTextAsync("You can put it back.");
        await LooksRightAsync(page, "preview" + shot);
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await WeekEndsAsync(page, Saturday);

        await ChangeAsync(page, "Monday");
        await LooksRightAsync(page, "changed" + shot);
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await WeekEndsAsync(page, thisMonday);
        await TonightIsAsync(page, title);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/shopping/{Text(monday)}?view=all");
        await Expect(Item(page, onion)).ToHaveClassAsync(new Regex("checked")); // the list moved whole, and the tick is its meal's
        await page.GotoAsync(fixture.BaseUrl + "/settings/at/mise.week_starts");
        await Expect(setting).ToContainTextAsync("Monday");
        await Expect(setting).ToBeInViewportAsync();

        await PreviewAsync(page, "Saturday");
        await Expect(what.First).ToHaveTextAsync("Your week will be Saturday to Friday.");
        await Expect(what.Filter(new() { HasText = "1 planned meal goes back to the list it was on" })).ToHaveCountAsync(1);
        await LooksRightAsync(page, "put-back" + shot);
        await page.GetByRole(AriaRole.Button, new() { Name = "Change to Saturday" }).ClickAsync();
        await Expect(page.Locator("#week-changed")).ToContainTextAsync("Your weeks start on Saturday now.");
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await WeekEndsAsync(page, Saturday);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/shopping/{Text(Saturday)}?view=all");
        await Expect(Item(page, onion)).ToHaveClassAsync(new Regex("checked"));
        await MarkShoppedAsync(api, Saturday, false);
    }

    [Fact]
    public async Task Somebody_who_looked_before_another_changed_it_is_told()
    {
        var slow = await fixture.SignInAsync("aubrey", width: 390, height: 844);
        await PreviewAsync(slow, "Monday");
        await ChangeAsync(await fixture.SignInAsync("aubrey"), "Monday");

        await slow.GetByRole(AriaRole.Button, new() { Name = "Change to Monday" }).ClickAsync();

        await Expect(slow.Locator("main")).ToContainTextAsync("Somebody has just changed this.");
        await Expect(slow.Locator("#week-changed")).ToHaveCountAsync(0);
    }

    /// <summary>The phone is away while weeks change. Its tick was for the list as it was, and goes with its meal to the week of its date; then the plan and list open offline by the new week.</summary>
    [Fact]
    public async Task A_phone_that_was_away_sends_its_tick_to_the_list_that_moved_and_keeps_the_new_week()
    {
        using var api = await fixture.ApiClientAsync("parent");
        var (title, mince, onion) = await PlanTonightAsync(api);
        var monday = Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7)); // at a weekend, the week before the one Saturday's list would be renamed to
        var phone = await fixture.SignInAsync("aubrey", width: 390, height: 844, serviceWorker: true);
        await SavedAsync(phone, "/mise/shopping/" + Text(Saturday), title);
        await SavedAsync(phone, "/mise/plan/" + Text(Saturday), title);
        await AwayAsync(phone);
        await phone.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await WeekEndsAsync(phone, Saturday);
        await phone.GotoAsync(fixture.BaseUrl + "/mise/shopping");
        await Item(phone, mince).GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(phone.Locator("#offline-bar")).ToContainTextAsync("1 tick will be sent when you're back.");

        await ChangeAsync(await fixture.SignInAsync("aubrey"), "Monday");

        await phone.Context.ClearCookiesAsync(new() { Name = "test-away" });
        await phone.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await phone.UntilAsync("() => document.readyState === 'complete' && !document.documentElement.hasAttribute('data-saved') && Object.keys(JSON.parse(localStorage.getItem('mise-ticks') || '{}')).length === 0");
        await phone.GotoAsync($"{fixture.BaseUrl}/mise/shopping/{Text(monday)}?view=all");
        await Expect(Item(phone, mince)).ToHaveClassAsync(new Regex("checked"));
        await Expect(Item(phone, onion)).ToHaveClassAsync(new Regex("checked"));

        // Its next look at what to keep brings the new week, under the new week's address.
        await phone.EvaluateAsync("sessionStorage.removeItem('foyer.saved')");
        await phone.GotoAsync(fixture.BaseUrl + "/mise/recipes");
        await SavedAsync(phone, "/mise/plan/" + Text(monday), title);
        await SavedAsync(phone, "/mise/shopping/" + Text(monday), title);
        await AwayAsync(phone);
        await phone.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await Expect(phone.Locator("#offline-bar")).ToContainTextAsync("You're offline.");
        await WeekEndsAsync(phone, monday);
        await TonightIsAsync(phone, title);
        await PlanUi.ShotAsync(phone, "week-offline-plan");
        // Any day of the week finds its list, whichever day an old link names.
        await phone.GotoAsync($"{fixture.BaseUrl}/mise/shopping/{Text(monday.AddDays(4))}");
        await Expect(Item(phone, mince).GetByRole(AriaRole.Checkbox)).ToHaveAttributeAsync("aria-checked", "true");
        await PlanUi.ShotAsync(phone, "week-offline-list");
    }

    private static Task TonightIsAsync(IPage page, string title) => Expect(page.Locator($".board [data-date='{PlanUi.Today()}']", new() { HasText = title })).ToHaveCountAsync(1);

    private Task AwayAsync(IPage page) => page.Context.AddCookiesAsync([new() { Name = "test-away", Value = "1", Url = fixture.BaseUrl }]);

    private static Task SavedAsync(IPage page, string path, string containing) => page.UntilAsync(
        "async ([path, text]) => { const s = await (await caches.open('foyer-pages-v1')).match(path); return !!s && (await s.text()).includes(text); }", new[] { path, containing });
}
