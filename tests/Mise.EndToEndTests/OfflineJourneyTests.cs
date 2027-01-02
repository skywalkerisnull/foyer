using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Mise away from home: the proxy answers 403 for everything (see <see cref="AwayFromHome"/>).</summary>
[Collection(E2eCollection.Name)]
public sealed class OfflineJourneyTests(E2eFixture fixture) : IAsyncDisposable
{
    private readonly List<string> plannedTonight = [];

    // Tonight is shared with other tests: whatever happens, leave it as it was.
    public async ValueTask DisposeAsync()
    {
        if (plannedTonight.Count == 0) return;
        using var api = await fixture.ApiClientAsync("parent");
        var week = System.Text.Json.Nodes.JsonNode.Parse(await api.GetStringAsync("mise/v1/weeks/" + PlanUi.Today()))!;
        foreach (var entry in week["entries"]?.AsArray() ?? [])
        {
            if (plannedTonight.Any(title => entry!["recipeTitle"]?.GetValue<string>().Contains(title) == true))
                await api.DeleteAsync($"mise/v1/meal-entries/{entry!["id"]}?withLeftovers=true");
        }
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..6];

    private Task<IPage> SignInAsync() => fixture.SignInAsync("aubrey", width: 390, height: 844, serviceWorker: true);

    /// <summary>A recipe for tonight with two things to buy, and the week's pages saved on the phone.</summary>
    private async Task<(string Title, string Mince, string Onion)> PlanTonightAsync(IPage page)
    {
        var tag = Tag();
        var (title, mince, onion) = ($"Offline pie {tag}", $"mince{tag}", $"onion{tag}");
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "4");
        await page.FillAsync("#ingredients", $"400 g {mince}\n2 {onion}");
        await StepsUi.FillAsync(page, $"Brown the {mince}.", $"Add the {onion}.");
        await StepsUi.SetMinutesAsync(page, 1, 10);
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        await PlanUi.PlanAsync(page, fixture.BaseUrl, PlanUi.Today(), "recipe", title);
        plannedTonight.Add(title);
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes"); // neither the plan nor the list is opened: they're saved anyway
        await page.UntilAsync(
            """
            async ([title, week]) => {
              const cache = await caches.open('foyer-pages-v1');
              const read = async (key) => { const saved = await cache.match(key); return saved ? await saved.text() : ''; };
              const plan = await read('/mise/plan/' + week);
              // The plan's recipe shelf names every recipe, planned or not.
              return plan.includes(title) && !plan.includes('Nothing planned for tonight') && (await read('/mise/shopping/' + week)).includes(title);
            }
            """, new[] { title, PlanUi.WeekOf(PlanUi.Today()) });
        return (title, mince, onion);
    }

    private async Task AwayAsync(IPage page) =>
        await page.Context.AddCookiesAsync([new() { Name = "test-away", Value = "1", Url = fixture.BaseUrl }]);

    private static Task HomeAsync(IPage page) => page.Context.ClearCookiesAsync(new() { Name = "test-away" });

    private static ILocator Item(IPage page, string name) => page.Locator("#shopping-items .shopping-item", new() { HasText = name });

    private static ILocator Bar(IPage page) => page.Locator("#offline-bar");

    /// <summary>A phone that dropped the page loads it again, by then perhaps with a connection.</summary>
    /// <summary>It was done and its answer never came, as on a shop's one bar of signal. The phone keeps it, and sends it again with the id it had: with another it would be done twice.</summary>
    [Fact]
    public async Task One_portion_less_as_the_signal_goes_is_one_less()
    {
        using var api = await fixture.ApiClientAsync("parent");
        using var made = await api.PostAsJsonAsync("mise/v1/freezer-batches", new { name = "Soup " + Guid.NewGuid().ToString("N")[..8], portions = 6 }, TestContext.Current.CancellationToken);
        var batch = (string)JsonNode.Parse(await made.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["id"]!;
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        var lost = new TaskCompletionSource();
        await page.RouteAsync($"**/mise/freezer/{batch}/adjust", async route =>
        {
            await route.FetchAsync(new() { MaxRedirects = 0 });
            await route.AbortAsync();
            lost.TrySetResult();
        }, new() { Times = 1 });
        var less = page.Locator($"form[action='/mise/freezer/{batch}/adjust']:has([name=delta][value='-1'])");
        await less.Locator("button").First.ClickAsync();
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        var again = await page.RunAndWaitForResponseAsync(() => page.EvaluateAsync("window.dispatchEvent(new Event('online'))"), r => r.Request.Method == "POST" && r.Url.EndsWith("/adjust", StringComparison.Ordinal));
        Assert.Equal(204, again.Status);
        await page.WaitForFunctionAsync("() => JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').length === 0");
        var left = JsonNode.Parse(await api.GetStringAsync("mise/v1/freezer-batches", TestContext.Current.CancellationToken))!["batches"]!.AsArray().Single(b => (string?)b!["id"] == batch);
        Assert.Equal(5, (int)left!["portions"]!);
    }

    [Fact]
    public async Task A_cook_started_offline_can_be_opened_again_online()
    {
        var page = await fixture.SignInAsync("alex", width: 390, height: 844);
        var answer = await page.GotoAsync(fixture.BaseUrl + "/mise/cook/offline?id=phone-x");
        Assert.Equal(200, answer!.Status);
        await Expect(page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex("Cook"));
    }

    [Fact]
    public async Task The_plan_and_list_open_away_from_home_and_ticks_are_sent_on_return()
    {
        var page = await SignInAsync();
        var (title, mince, onion) = await PlanTonightAsync(page);
        await AwayAsync(page);

        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } planShots)
            await page.ScreenshotAsync(new() { Path = Path.Combine(planShots, "offline-plan-390.png"), FullPage = true });
        await Expect(page.GetByText(title).Filter(new() { Visible = true }).First).ToBeVisibleAsync();
        await Expect(Bar(page)).ToHaveTextAsync(new Regex(@"^You're offline\. Saved today at \d+:\d\d"));

        await page.Locator(".tabs .tab", new() { HasText = "Shopping" }).ClickAsync();
        await Expect(Item(page, mince)).ToHaveCountAsync(1);
        Assert.NotEqual("none", await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.tabs')).borderTopStyle")); // styled
        await Item(page, mince).GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(Item(page, mince).GetByRole(AriaRole.Checkbox)).ToHaveAttributeAsync("aria-checked", "true");
        await Item(page, onion).GetByRole(AriaRole.Checkbox).ClickAsync();
        await Item(page, onion).GetByRole(AriaRole.Checkbox).ClickAsync(); // a change of mind: the last answer counts
        await Expect(Bar(page)).ToContainTextAsync("2 ticks will be sent when you're back.");
        await Expect(page.Locator("#said")).ToBeHiddenAsync();
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots)
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "offline-390.png") });

        // Kept when the app is closed and opened again.
        await page.ReloadAsync();
        await Expect(Item(page, mince).GetByRole(AriaRole.Checkbox)).ToHaveAttributeAsync("aria-checked", "true");

        // A page that isn't saved says so.
        await page.GotoAsync(fixture.BaseUrl + "/mise/products");
        await Expect(page.Locator("h1")).ToHaveTextAsync("You're offline");
        await page.GotoAsync(fixture.BaseUrl + "/mise/shopping");
        await Expect(Item(page, mince)).ToHaveCountAsync(1);

        // Home again: sent by itself, and the real list takes over.
        await HomeAsync(page);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await Expect(page.Locator("html[data-saved]")).ToHaveCountAsync(0);
        await Expect(Bar(page)).ToBeHiddenAsync();
        await Expect(Item(page, mince)).ToHaveClassAsync(new Regex("checked"));
        await Expect(Item(page, onion)).Not.ToHaveClassAsync(new Regex("checked"));
        Assert.Equal(0, await page.EvaluateAsync<int>("Object.keys(JSON.parse(localStorage.getItem('mise-ticks') || '{}')).length"));

        // Really stored: someone else sees it.
        var other = await fixture.SignInAsync("child-ella");
        await other.GotoAsync(fixture.BaseUrl + "/mise/shopping?view=all");
        await Expect(Item(other, mince)).ToHaveClassAsync(new Regex("checked"));
        await other.Context.CloseAsync();
        await page.Context.CloseAsync();
    }

    /// <summary>Mise's records are replaced when it moves in for good. What a phone kept from the trial isn't done to the real plan, and it says so; what was done since is.</summary>
    [Fact]
    public async Task What_was_kept_before_mises_records_were_replaced_is_refused_and_said()
    {
        var page = await SignInAsync();
        var (_, mince, onion) = await PlanTonightAsync(page);
        await AwayAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/shopping");
        await page.EvaluateAsync("foyer.queue('/mise/pantry', [['name', 'from the trial'], ['location', '1']], 'Add from the trial')");
        await Item(page, mince).GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(Item(page, mince).GetByRole(AriaRole.Checkbox)).ToHaveAttributeAsync("aria-checked", "true");

        await using var db = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        async Task SayAsync(string what)
        {
            await using var command = db.CreateCommand("COMMENT ON SCHEMA mise IS " + what);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await page.WaitForTimeoutAsync(50);
        await SayAsync($"'Replaced {DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}'");
        try
        {
            await page.WaitForTimeoutAsync(50);
            await Item(page, onion).GetByRole(AriaRole.Checkbox).ClickAsync();
            await Expect(Item(page, onion).GetByRole(AriaRole.Checkbox)).ToHaveAttributeAsync("aria-checked", "true");
            await HomeAsync(page);
            await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
            await Expect(page.Locator("html[data-saved]")).ToHaveCountAsync(0);
            var said = page.Locator("#sync-bar");
            await Expect(said).ToContainTextAsync("Couldn't save “Add from the trial”. It was done before Mise's records were replaced. If it's still wanted, do it again.");
            await Expect(said).ToContainTextAsync($"Couldn't save “Have it: {mince}”");
            await Expect(Item(page, onion)).ToHaveClassAsync(new Regex("checked"));
            await Expect(Item(page, mince)).Not.ToHaveClassAsync(new Regex("checked"));
            Assert.Equal("0 0", await page.EvaluateAsync<string>("Object.keys(JSON.parse(localStorage.getItem('mise-ticks') || '{}')).length + ' ' + foyer.waiting().length"));
            await page.GotoAsync(fixture.BaseUrl + "/mise/pantry");
            await Expect(page.Locator("main")).Not.ToContainTextAsync("from the trial");
        }
        finally
        {
            await SayAsync("NULL");
        }

        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Losing_signal_on_an_open_list_keeps_the_tick()
    {
        var page = await SignInAsync();
        var (_, mince, _) = await PlanTonightAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/shopping");
        await AwayAsync(page);

        await Item(page, mince).GetByRole(AriaRole.Checkbox).ClickAsync();

        await Expect(Bar(page)).ToContainTextAsync("You're offline. 1 tick will be sent when you're back.");
        await Expect(Item(page, mince).GetByRole(AriaRole.Checkbox)).ToHaveAttributeAsync("aria-checked", "true");
        await Expect(page.Locator("#said")).ToBeHiddenAsync();

        await HomeAsync(page);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await Expect(Bar(page)).ToBeHiddenAsync();
        await page.ReloadAsync();
        await Expect(Item(page, mince)).ToHaveClassAsync(new Regex("checked"));
        await page.Context.CloseAsync();
    }

    /// <summary>Foyer answers and Mise doesn't, or won't have them: the ticks wait, and the page isn't loaded again and again for them.</summary>
    [Theory]
    [InlineData("**/mise/shopping/*/check")]
    [InlineData("**/mise/shopping/*")]
    public async Task Ticks_mise_wont_take_wait_without_the_page_loading_again_and_again(string what)
    {
        var page = await SignInAsync();
        var (_, mince, _) = await PlanTonightAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/shopping");
        await AwayAsync(page);
        await Item(page, mince).GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(Bar(page)).ToContainTextAsync("1 tick will be sent when you're back.");

        // Its container is being replaced, say. A page itself still comes, so it's only the ticks that can have it loaded again.
        var (asked, loads) = (0, 0);
        await page.RouteAsync(what, async route =>
        {
            if (route.Request.IsNavigationRequest) { await route.ContinueAsync(); return; }
            asked++;
            await route.FulfillAsync(new() { Status = 503, Headers = new Dictionary<string, string> { ["X-Foyer"] = "test" }, Body = "" });
        });
        page.Load += (_, _) => loads++;
        await HomeAsync(page);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await page.WaitForTimeoutAsync(5000);
        Assert.InRange(loads, 0, 1);
        Assert.InRange(asked, 1, 3);
        Assert.Equal(1, await page.EvaluateAsync<int>("Object.keys(JSON.parse(localStorage.getItem('mise-ticks'))).length"));
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("1 tick still to send.");

        await page.UnrouteAllAsync();
        // Once they're sent the page loads itself again, and a reload of ours before that would run into it.
        await page.EvaluateAsync("() => { window.before = true; window.dispatchEvent(new Event('online')); }");
        await page.WaitForFunctionAsync("() => !window.before && document.readyState === 'complete'");
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
        await page.ReloadAsync();
        await Expect(Item(page, mince)).ToHaveClassAsync(new Regex("checked"));
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Signing_out_removes_the_saved_pages()
    {
        var page = await SignInAsync();
        await PlanTonightAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/more");
        await page.Locator("#me > summary").ClickAsync();
        await page.Locator("#me form[action='/signout'] button").ClickAsync();
        await page.WaitForURLAsync(u => !u.Contains("/mise/more", StringComparison.Ordinal));
        await AwayAsync(page);

        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");

        await Expect(page.Locator("h1")).ToHaveTextAsync("You're offline");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_page_left_open_over_a_deploy_reloads_but_not_over_something_half_typed()
    {
        var page = await SignInAsync();
        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        await page.EvaluateAsync("window.before = true");
        await page.FillAsync("#fz-name", "Half typ");
        await page.Context.AddCookiesAsync([new() { Name = "test-version", Value = "newer", Url = fixture.BaseUrl }]);
        await page.EvaluateAsync("document.dispatchEvent(new Event('visibilitychange'))");
        await Expect(page.Locator("#update-bar")).ToContainTextAsync("Foyer has been updated. Update now");
        await page.EvaluateAsync("new Promise(r => setTimeout(r, 2500))"); // long enough to have reloaded
        Assert.True(await page.EvaluateAsync<bool>("window.before === true"));

        await page.FillAsync("#fz-name", "");
        await page.EvaluateAsync("document.activeElement.blur()");
        await page.WaitForFunctionAsync("() => window.before === undefined");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task The_worker_notices_a_new_build_replaces_itself_and_reloads_the_open_page()
    {
        var page = await SignInAsync();
        const string shells = "async () => (await caches.keys()).filter(k => k.startsWith('foyer-shell-')).join()";
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes");
        await TakenAsync(page);
        Assert.StartsWith("foyer-shell-" + await page.Locator("meta[name=foyer-build]").GetAttributeAsync("content") + "-", await page.EvaluateAsync<string>(shells));
        await page.EvaluateAsync("window.before = true");

        // A deploy; then anything the worker fetches tells it, with nobody touching the page.
        await page.Context.AddCookiesAsync([new() { Name = "test-version", Value = "newer", Url = fixture.BaseUrl }]);
        await page.EvaluateAsync("fetch('/mise/_assets/css/mise.css')");

        await page.WaitForFunctionAsync("() => window.before === undefined");
        await page.UntilAsync("async () => (await caches.keys()).filter(k => k.startsWith('foyer-shell-')).every(k => k.startsWith('foyer-shell-newer-'))");

        // Once, not over and over.
        await page.EvaluateAsync("window.before = true");
        await page.EvaluateAsync("new Promise(r => setTimeout(r, 3000))");
        Assert.True(await page.EvaluateAsync<bool>("window.before === true"));
        await page.Context.CloseAsync();
    }

    /// <summary>What's saved is only for when Foyer doesn't answer: a phone that can't read it, or never finishes reading, still opens every page.</summary>
    [Theory]
    [InlineData("fails")]
    [InlineData("hangs")]
    public async Task Pages_open_when_the_phone_cant_read_what_it_saved(string storage)
    {
        var page = await SignInAsync();
        await TakenAsync(page);
        await StorageGoesAsync(page, storage);

        foreach (var (path, title) in new[] { ("/mise/recipes", "Recipes"), ("/mise/pantry", "What we have"), ("/mise/recipes", "Recipes") })
        {
            var answer = await page.GotoAsync(fixture.BaseUrl + path, new() { Timeout = 10_000 });
            Assert.True(answer!.FromServiceWorker);
            await Expect(page.Locator("h1")).ToContainTextAsync(title);
            await Expect(page.Locator("html[data-saved], html[data-offline]")).ToHaveCountAsync(0);
            Assert.NotEqual("none", await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.tabs')).borderTopStyle")); // styled
        }

        await page.Context.CloseAsync();
    }

    /// <summary>Reading what's kept takes longer than the worker waits before it asks Foyer too, and asking gets nowhere: a signal too weak to answer, or none. The kept file still comes.</summary>
    [Theory]
    [InlineData("slow-silent")]
    [InlineData("slow-offline")]
    public async Task A_kept_file_is_used_however_slowly_its_read_when_asking_gets_nowhere(string storage)
    {
        var page = await SignInAsync();
        await TakenAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        // Mise's own: Feeding has one on every page. Kept as this page asked for it: it isn't one of those the worker fetches by its plain name.
        var script = (await page.Locator("script[src*='/mise/_assets/js/signalr.min.js?v=']").GetAttributeAsync("src"))!;
        await page.WaitForFunctionAsync("async (file) => !!(await caches.match(file))", script);
        await StorageGoesAsync(page, storage);

        Assert.Equal("200", await page.EvaluateAsync<string>("""
            (file) => Promise.race([fetch(file).then((r) => String(r.status), () => 'failed'), new Promise((r) => setTimeout(r, 8000, 'never came'))])
            """, script));
        await page.Context.CloseAsync();
    }

    /// <summary>From here the worker has the trouble with what it saved that <see cref="AwayFromHome"/> has by this name.</summary>
    private async Task StorageGoesAsync(IPage page, string how)
    {
        await page.Context.AddCookiesAsync([new() { Name = "test-storage", Value = how, Url = fixture.BaseUrl }]);
        await page.EvaluateAsync("""
            async () => {
              const registration = await navigator.serviceWorker.ready, old = registration.active;
              await registration.update();
              while (registration.active === old || registration.active.state !== 'activated') await new Promise((r) => setTimeout(r, 50));
            }
            """);
    }

    [Fact]
    public async Task A_tab_is_one_request_for_its_page_and_nothing_else()
    {
        var page = await SignInAsync();
        await page.SetViewportSizeAsync(390, 844);
        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await TakenAsync(page);
        await page.ReloadAsync(); // its files are kept from here
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Context.Request += (_, r) =>
        {
            if (r.Method == "GET") asked.Enqueue((FromTheWorker(r) ? "worker " : "page ") + new Uri(r.Url).PathAndQuery + (r.Headers.ContainsKey("hx-request") ? " (swap)" : ""));
        };

        var tab = page.Locator(".tabs .tab[href='/mise/recipes']");
        await tab.ClickAsync();
        await page.WaitForURLAsync("**/recipes");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Recipes");
        await Expect(tab).ToHaveAttributeAsync("aria-current", "page");
        // Swapped in: no new page, so no files and nothing through the worker. The small numbers on the bell and tabs come after it.
        Assert.Equal(["page /mise/recipes (swap)"], asked.Where(a => !a.Contains("/_parts/", StringComparison.Ordinal) && !a.Contains("/attention/count", StringComparison.Ordinal)));
        await page.Context.CloseAsync();
    }

    // Playwright for .NET has no property for it, but a worker's request has no frame.
    private static bool FromTheWorker(IRequest request)
    {
        try { return request.Frame is null; }
        catch (PlaywrightException e) when (e.Message.Contains("Service Worker", StringComparison.OrdinalIgnoreCase)) { return true; }
        catch (PlaywrightException) { return false; }
    }

    /// <summary>The worker answers for this page. One that opened just as the first worker took over isn't its own until it's opened again.</summary>
    private static async Task TakenAsync(IPage page)
    {
        await page.EvaluateAsync("() => navigator.serviceWorker.ready");
        await page.WaitForFunctionAsync("async () => (await navigator.serviceWorker.getRegistration())?.active?.state === 'activated'");
        if (await page.EvaluateAsync<bool>("() => navigator.serviceWorker.controller === null")) await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");
    }

    private static Task BackOnlineAsync(IPage page) => page.EvaluateAsync("window.dispatchEvent(new Event('online'))");

    /// <summary>Everything has been sent, and the saved page has made way for the real one.</summary>
    private static Task SentAsync(IPage page) => page.UntilAsync(
        "() => document.readyState === 'complete' && !document.documentElement.hasAttribute('data-saved') && JSON.parse(localStorage.getItem('foyer.outbox') || '[]').length === 0");

    /// <summary>Waits for an address to be saved on the phone (as its content is now, when <paramref name="containing"/> is given).</summary>
    private static Task SavedAsync(IPage page, string path, string containing = "") => page.UntilAsync(
        "async ([path, text]) => { const s = await (await caches.open('foyer-pages-v1')).match(path); return !!s && (await s.text()).includes(text); }", new[] { path, containing });

    private static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"offline-{name}.png") });
    }

    private static string RecipeIdOf(string href) => Regex.Match(href, "[0-9a-f-]{36}").Value;

    [Fact]
    public async Task Tonights_meal_is_cooked_start_to_finish_away_from_home()
    {
        var page = await SignInAsync();
        var (title, mince, _) = await PlanTonightAsync(page);
        await SavedAsync(page, "/mise/offline/data", title);
        var id = RecipeIdOf(await page.EvaluateAsync<string>(
            "async (title) => JSON.parse(await (await (await caches.open('foyer-pages-v1')).match('/mise/offline/data')).text()).recipes.find(r => r.title === title).id", title));
        await SavedAsync(page, "/mise/offline/recipes/" + id);
        await SavedAsync(page, "/mise/recipes/" + id, mince);
        await AwayAsync(page);
        await page.Context.AddInitScriptAsync(CookLiveJourneyTests.Screen);

        // The recipe itself.
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}");
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync(title);

        // From the plan's Cook tab, through the start sheet, whose sums are done here.
        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        await ShotAsync(page, "cook");
        await page.Locator(".tonight__actions a[href*='" + id + "']").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        await page.Locator("label", new() { HasText = "Start now" }).ClickAsync();
        await page.FillAsync("#oc-servings", "6");
        await page.FillAsync("#oc-extra", "2");
        await Expect(page.Locator("#oc-preview")).ToContainTextAsync("Ingredients scaled ×2"); // serves 4, 6 + 2 to freeze
        await Expect(page.Locator("#oc-preview .start-needs h3")).ToHaveTextAsync("What you'll need");
        await Expect(page.Locator("#oc-preview .ing", new() { HasText = mince })).ToContainTextAsync("800 g");
        await ShotAsync(page, "prep");
        await Expect(page.Locator("#oc-start")).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(page.Locator("#oc-times")).ToHaveTextAsync(new Regex("^Start .+ · eat "));
        await page.ClickAsync("#oc-start");

        // The Cook tab goes back to it, rather than starting it again.
        await Expect(page.Locator(".step__text")).ToHaveTextAsync($"Brown the {mince}.");
        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        await Expect(page.Locator(".tonight__actions a[href*='" + id + "']")).ToHaveCountAsync(0);
        await page.Locator(".tonight__actions").GetByRole(AriaRole.Link, new() { Name = "Cooking now" }).ClickAsync();
        await Expect(page.Locator(".step__text")).ToHaveTextAsync($"Brown the {mince}.");
        var tick = page.GetByRole(AriaRole.Checkbox, new() { Name = mince });
        await Expect(tick).ToContainTextAsync("×2 of 400 g");
        await tick.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start", Exact = true }).ClickAsync();
        await Expect(page.Locator(".timer--running .timer__time")).ToHaveTextAsync(new Regex("^(10:00|9:5\\d)$"));
        await ShotAsync(page, "step");

        // Closing the app loses nothing.
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = mince })).ToHaveAttributeAsync("aria-checked", "true");
        await Expect(page.Locator(".timer--running")).ToHaveCountAsync(1);

        // Ten minutes later it rings, and is given five more, twice.
        await page.EvaluateAsync("() => { const now = Date.now; Date.now = () => now() + 601000; }");
        await Expect(page.Locator(".timer--done")).ToHaveCountAsync(1);
        var more = page.GetByRole(AriaRole.Button, new() { Name = "5 more minutes", Exact = true });
        await more.ClickAsync();
        await Expect(page.Locator(".timer--running .timer__time")).ToHaveTextAsync(new Regex("^(5:00|4:5\\d)$"));
        await more.ClickAsync();
        await Expect(page.Locator(".timer--running .timer__time")).ToHaveTextAsync(new Regex("^(10:00|9:5\\d)$"));

        // The screen stays on, unless it's told not to; that's remembered here too.
        await Expect(page.Locator("#screen-on")).ToHaveAttributeAsync("aria-pressed", "true");
        await page.ClickAsync("#screen-on");
        await page.ReloadAsync();
        await Expect(page.Locator("#screen-on")).ToHaveAttributeAsync("aria-pressed", "false");
        await page.ClickAsync("#screen-on");
        await Expect(page.Locator("#screen-on")).ToHaveAttributeAsync("aria-pressed", "true");

        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Done", Exact = true }).ClickAsync();
        await ShotAsync(page, "finish");
        await page.ClickAsync("#oc-done");
        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");

        await HomeAsync(page);
        await BackOnlineAsync(page);
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        await Expect(page.Locator(".freezer-item", new() { HasText = title }).Locator(".item-amount")).ToHaveTextAsync("2 portions");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(PlanUi.Today())}/day/{PlanUi.Today()}");
        await Expect(PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title })).ToContainTextAsync("Had it");
        await page.Context.CloseAsync();
    }

    /// <summary>In one press, or, well before the time to eat, one more.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ordinary_dinner_is_finished_in_one_press_away_from_home(bool early)
    {
        var page = await SignInAsync();
        var (title, _, _) = await PlanTonightAsync(page);
        await SavedAsync(page, "/mise/offline/data", title);
        var id = RecipeIdOf(await page.EvaluateAsync<string>(
            "async (title) => JSON.parse(await (await (await caches.open('foyer-pages-v1')).match('/mise/offline/data')).text()).recipes.find(r => r.title === title).id", title));
        await SavedAsync(page, "/mise/offline/recipes/" + id);
        await AwayAsync(page);

        await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
        await page.Locator(".tonight__actions a[href*='" + id + "']").ClickAsync();
        await page.Locator("label", new() { HasText = early ? "Eat at a set time" : "Start now" }).ClickAsync();
        if (early) await page.FillAsync("#oc-serve", PlanUi.Now().AddHours(2).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        await page.FillAsync("#oc-extra", "0");
        await page.ClickAsync("#oc-start");
        // The second tap of a double tap on Next is ignored: the last step stays up.
        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).DblClickAsync();
        await Expect(page.Locator("#step-h")).ToHaveTextAsync("Step 2 of 2");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        await page.GetByRole(AriaRole.Button, new() { Name = "Finish", Exact = true }).ClickAsync();
        if (early)
        {
            await Expect(page.Locator(".cook-finish__head h2")).ToHaveTextAsync("Finish now?");
            await Expect(page.Locator(".cook-finish__head")).ToContainTextAsync("It's for ");
            await ShotAsync(page, "finish-now");
            await page.ClickAsync("#oc-done");
        }

        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");

        await HomeAsync(page);
        await BackOnlineAsync(page);
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(PlanUi.Today())}/day/{PlanUi.Today()}");
        await Expect(PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title })).ToContainTextAsync("Had it");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_later_nights_portions_are_cooked_and_frozen_away_from_home_too()
    {
        var page = await SignInAsync();
        var (title, mince, _) = await PlanTonightAsync(page);
        using var api = await fixture.ApiClientAsync("parent");
        var (today, ct) = (PlanUi.Today(), TestContext.Current.CancellationToken);
        async Task<System.Text.Json.JsonElement> EntryAsync(string date, string has) =>
            (await api.GetFromJsonAsync<System.Text.Json.JsonElement>("mise/v1/weeks/" + date, ct)).GetProperty("entries").EnumerateArray().Single(e => e.ToString().Contains(has));
        var tonight = (await EntryAsync(today, title)).GetProperty("id").GetString();
        // More days on than the fridge keeps it, so it's to be frozen.
        var on = DateOnly.Parse(today).AddDays(4).ToString("yyyy-MM-dd");
        var made = await api.PostAsJsonAsync("mise/v1/meal-entries", new { date = on, slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = tonight, servings = 3 }, ct);
        made.EnsureSuccessStatusCode();
        var later = (await made.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).GetProperty("id").GetString()!;
        try
        {
            // Planned from somewhere else, so this page doesn't know to save again before its five minutes are up.
            await page.EvaluateAsync("sessionStorage.removeItem('foyer.saved')");
            await page.ReloadAsync();
            // As tonight's leftovers, not only as a meal of its own: a save under way read this week before it was planned, and next week after.
            await SavedAsync(page, "/mise/offline/data", $"\"entryId\":\"{later}\"");
            var id = RecipeIdOf(await page.EvaluateAsync<string>(
                "async (title) => JSON.parse(await (await (await caches.open('foyer-pages-v1')).match('/mise/offline/data')).text()).recipes.find(r => r.title === title).id", title));
            await SavedAsync(page, "/mise/offline/recipes/" + id);
            await AwayAsync(page);

            await page.GotoAsync(fixture.BaseUrl + "/mise/cook");
            await page.Locator(".tonight__actions a[href*='" + id + "']").ClickAsync();
            await page.Locator("label", new() { HasText = "Start now" }).ClickAsync();
            await page.FillAsync("#oc-servings", "5");
            await page.FillAsync("#oc-extra", "0");
            await Expect(page.Locator("#oc-later")).ToHaveTextAsync("Plus 3 for later, cooked with it.");
            await Expect(page.Locator("#oc-preview .ing", new() { HasText = mince })).ToContainTextAsync("800 g"); // 400 g serves 4, and it's for 5 + 3
            await page.ClickAsync("#oc-start");
            await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).ClickAsync();
            await Expect(page.Locator(".cook-freeze-now")).ToContainTextAsync($"3 portions of {title} for ");
            await HomeAsync(page);
        }
        finally
        {
            await api.DeleteAsync("mise/v1/meal-entries/" + later, ct);
        }

        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_dishs_vegetables_changed_on_the_offline_start_sheet_are_cooked_and_saved_to_the_plan_on_return()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await SignInAsync();
        var tag = Tag();
        var (beef, veg) = ($"Offline beef {tag}", $"Offline veg {tag}");
        // Next week (saved on the phone as this week is), away from tonight's shared slot.
        var date = DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd").AddDays(7).ToString("yyyy-MM-dd");
        using var api = await fixture.ApiClientAsync("parent");
        async Task<string> PostAsync(string url, object body)
        {
            var r = await api.PostAsJsonAsync(url, body, ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            Assert.True(r.IsSuccessStatusCode, text);
            return System.Text.Json.Nodes.JsonNode.Parse(text)!["id"]!.GetValue<string>();
        }

        var beefId = await PostAsync("mise/v1/recipes", new { title = beef, servings = 4, ingredients = new[] { new { name = $"beef{tag}", quantity = 1.0, unit = "kg" } }, steps = new[] { "Fry the beef." } });
        var vegId = await PostAsync("mise/v1/recipes", new
        {
            title = veg, servings = 4,
            ingredients = new object[]
            {
                new { name = $"pumpkin{tag}", quantity = 500.0, unit = "g", pickGroup = "Vegetables", pickedByDefault = true },
                new { name = $"parsnip{tag}", quantity = 300.0, unit = "g", pickGroup = "Vegetables", pickedByDefault = true },
                new { name = $"carrot{tag}", quantity = 300.0, unit = "g", pickGroup = "Vegetables", pickedByDefault = false },
            },
            steps = new[] { "Roast the vegetables." },
        });
        var meal = await PostAsync("mise/v1/meal-entries", new { date, slot = "MEAL_SLOT_DINNER", recipeId = beefId, servings = 4 });
        await PostAsync("mise/v1/meal-entries", new { date, slot = "MEAL_SLOT_DINNER", recipeId = vegId, withEntryId = meal, course = "COURSE_SIDE" });
        try
        {
            await page.EvaluateAsync("sessionStorage.removeItem('foyer.saved')"); // the plan was changed behind this phone's back
            await page.GotoAsync(fixture.BaseUrl + "/mise/recipes");
            await SavedAsync(page, "/mise/offline/data", veg);
            await SavedAsync(page, "/mise/offline/recipes/" + beefId);
            await SavedAsync(page, "/mise/offline/recipes/" + vegId);
            await AwayAsync(page);

            await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{beefId}/prep?entry={meal}&week={PlanUi.WeekOf(date)}");
            await Expect(page.Locator("#oc-dishes")).ToBeCheckedAsync();
            var dishPicks = page.Locator(".start-sheet__dish-picks");
            await Expect(dishPicks.Locator(".field__label")).ToHaveTextAsync($"{veg} · Vegetables");
            var preview = page.Locator("#oc-preview");
            await Expect(preview.Locator(".ing", new() { HasText = $"pumpkin{tag}" })).ToHaveCountAsync(1);
            await dishPicks.Locator("label", new() { HasText = $"pumpkin{tag}" }).ClickAsync();
            await dishPicks.Locator("label", new() { HasText = $"carrot{tag}" }).ClickAsync();
            await Expect(preview.Locator(".ing", new() { HasText = $"carrot{tag}" })).ToHaveCountAsync(1);
            await Expect(preview.Locator(".ing", new() { HasText = $"pumpkin{tag}" })).ToHaveCountAsync(0);

            // Hidden, and left out, while the beef is cooked alone; back as they were with the whole meal.
            await page.Locator("#oc-dishes").UncheckAsync();
            await Expect(dishPicks).ToBeHiddenAsync();
            await page.Locator("#oc-dishes").CheckAsync();
            await Expect(dishPicks.Locator($"input[value$=':carrot{tag}']")).ToBeCheckedAsync();

            await page.ClickAsync("#oc-start");
            await Expect(page.Locator(".step__text")).ToHaveCountAsync(1);
            await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");

            await HomeAsync(page);
            await BackOnlineAsync(page);
            await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
            await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(date)}/day/{date}");
            await Expect(PlanUi.DayPanel(page).Locator("details.meal-picks summary")).ToHaveTextAsync($"Vegetables: Parsnip{tag}, carrot{tag}");
        }
        finally
        {
            await api.DeleteAsync($"mise/v1/meal-entries/{meal}", ct);
            await page.Context.CloseAsync();
        }
    }

    [Fact]
    public async Task Both_amounts_and_those_in_the_steps_are_worked_out_offline()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await SignInAsync();
        var title = $"Offline loaf {Tag()}";
        var date = DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd").AddDays(7).ToString("yyyy-MM-dd");
        using var api = await fixture.ApiClientAsync("parent");
        async Task<string> PostAsync(string url, object body)
        {
            var r = await api.PostAsJsonAsync(url, body, ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            Assert.True(r.IsSuccessStatusCode, text);
            return System.Text.Json.Nodes.JsonNode.Parse(text)!["id"]!.GetValue<string>();
        }

        var id = await PostAsync("mise/v1/recipes", new
        {
            title, servings = 2,
            ingredients = new object[] { new { name = "dry yeast", quantity = 1.5, unit = "g", secondQuantity = 0.5, secondUnit = "tsp" }, new { name = "flour", quantity = 500.0, unit = "g", secondQuantity = 4.0, secondUnit = "cup" } },
            method = new object[] { new { text = "Whisk {yeast} into {flour}." } },
        });
        await PostAsync($"mise/v1/recipes/{id}/notes", new { text = "Less <yeast>, and a longer rest" });
        var meal = await PostAsync("mise/v1/meal-entries", new { date, slot = "MEAL_SLOT_DINNER", recipeId = id, servings = 4 });
        try
        {
            await page.EvaluateAsync("sessionStorage.removeItem('foyer.saved')"); // the plan was changed behind this phone's back
            await page.GotoAsync(fixture.BaseUrl + "/mise/recipes");
            await SavedAsync(page, "/mise/offline/data", title);
            await SavedAsync(page, "/mise/offline/recipes/" + id);
            await AwayAsync(page);

            await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/prep?entry={meal}&week={PlanUi.WeekOf(date)}");
            await Expect(page.Locator("#oc-preview .ing", new() { HasText = "dry yeast" }).Locator(".ing__qty")).ToHaveTextAsync("3 g · 1 tsp");
            // What was noted last time comes along, as the sheet has it at home.
            await Expect(page.Locator("#latest-note summary")).ToHaveTextAsync("Last time: Less <yeast>, and a longer rest");
            await page.ClickAsync("#latest-note summary");
            await Expect(page.Locator("#latest-note p").Last).ToContainTextAsync(", today");
            await page.ClickAsync("#latest-note summary");
            await Expect(page.Locator("body")).Not.ToContainTextAsync("{");
            await ShotAsync(page, "measures-start");
            await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
            await ShotAsync(page, "measures-start-dark");
            await page.ClickAsync("#oc-start");
            await Expect(page.Locator(".step__text")).ToHaveTextAsync("Whisk 3 g (1 tsp) yeast into 1 kg (8 cups) flour.");
            await Expect(page.Locator(".cook-tick").First).ToContainTextAsync("3 g · 1 tsp dry yeast");
            await Expect(page.Locator(".cook-tick").First).ToContainTextAsync("×2 of 1½ g · ½ tsp");
            await ShotAsync(page, "measures-step-dark");
            await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
            await ShotAsync(page, "measures-step");
        }
        finally
        {
            await HomeAsync(page);
            await api.DeleteAsync($"mise/v1/meal-entries/{meal}", ct);
            await page.Context.CloseAsync();
        }
    }

    [Fact]
    public async Task A_shared_cook_carries_on_when_the_signal_goes_and_everyone_sees_it_after()
    {
        var page = await SignInAsync();
        var (title, mince, _) = await PlanTonightAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes?q=" + Uri.EscapeDataString(title));
        var id = RecipeIdOf((await page.Locator("a.recipe-row").First.GetAttributeAsync("href"))!);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{id}/prep?when=now&start=1");
        await page.Locator(".start-confirm").GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath.StartsWith("/mise/cook/sessions/", StringComparison.Ordinal));
        var session = new Uri(page.Url).AbsolutePath;
        await SavedAsync(page, "/mise/offline/data", session.Split('/')[^1]);
        await AwayAsync(page);

        // The press that finds there's no signal isn't lost.
        await page.Locator(".cook-phone").GetByRole(AriaRole.Checkbox, new() { Name = mince }).ClickAsync();
        await Expect(page.Locator("#offline-cook").GetByRole(AriaRole.Checkbox, new() { Name = mince })).ToHaveAttributeAsync("aria-checked", "true");
        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).ClickAsync();
        await Expect(page.Locator("#step-h")).ToHaveTextAsync("Step 2 of 2");
        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("2 changes to send");

        await HomeAsync(page);
        await BackOnlineAsync(page);
        await Expect(page.Locator("#cook-live")).ToHaveCountAsync(1);
        await page.GotoAsync(fixture.BaseUrl + session + "/steps");
        await Expect(page.Locator(".steplist__item--done")).ToHaveCountAsync(1);
        await page.GotoAsync(fixture.BaseUrl + session + "?step=1");
        await Expect(page.Locator(".cook-phone").GetByRole(AriaRole.Checkbox, new() { Name = mince })).ToHaveAttributeAsync("aria-checked", "true");
        await page.GotoAsync(fixture.BaseUrl + session + "/finish");
        await page.ClickAsync("#finish");
        await Expect(page.Locator("#cook-finished")).ToBeVisibleAsync();
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Pantry_freezer_and_plan_changes_wait_show_and_are_sent_once()
    {
        var page = await SignInAsync();
        var tag = Tag();
        await page.GotoAsync(fixture.BaseUrl + "/mise/pantry");
        await page.FillAsync("#pt-name", "tin" + tag);
        await page.Locator("form[action='/mise/pantry'] button").ClickAsync();
        await Expect(page.Locator(".pantry-item", new() { HasText = "tin" + tag })).ToHaveCountAsync(1);
        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        await page.FillAsync("#fz-name", "Stew " + tag);
        await page.ClickAsync("button:has-text('Add to freezer')");
        var stew = page.Locator(".freezer-item", new() { HasText = "Stew " + tag });
        await Expect(stew).ToHaveCountAsync(1);
        var (title, _, _) = await PlanTonightAsync(page);
        var day = $"/mise/plan/{PlanUi.WeekOf(PlanUi.Today())}/day/{PlanUi.Today()}";
        await SavedAsync(page, "/mise/pantry", "tin" + tag);
        await SavedAsync(page, "/mise/freezer", "Stew " + tag);
        await SavedAsync(page, day, title);
        await AwayAsync(page);

        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        await stew.GetByRole(AriaRole.Button, new() { Name = "One fewer portion" }).ClickAsync();
        await stew.GetByRole(AriaRole.Button, new() { Name = "One fewer portion" }).ClickAsync();
        await Expect(stew.Locator(".item-amount")).ToHaveTextAsync("2 portions");
        await page.ReloadAsync();
        await Expect(stew.Locator(".item-amount")).ToHaveTextAsync("2 portions"); // shown again on the saved page
        await page.GotoAsync(fixture.BaseUrl + "/mise/pantry");
        await page.Locator(".pantry-item", new() { HasText = "tin" + tag }).GetByRole(AriaRole.Button, new() { Name = "run out" }).ClickAsync();
        await Expect(page.Locator(".pantry-item", new() { HasText = "tin" + tag })).ToBeHiddenAsync();

        // A meal added offline shows on its day, and another can be taken back before it's sent.
        foreach (var slot in new[] { 1, 2 })
        {
            await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{PlanUi.WeekOf(PlanUi.Today())}/add?date={PlanUi.Today()}&slot={slot}");
            await page.FillAsync("#oc-find", title);
            await page.Locator(".oc-add:visible button").ClickAsync();
            await Expect(page.GetByText(title + " · waiting to be sent").Last).ToBeVisibleAsync();
        }

        await page.GotoAsync(fixture.BaseUrl + "/mise/plan");
        await page.Locator("#sync-bar summary").ClickAsync();
        await ShotAsync(page, "changes");
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo " + title }).Last.ClickAsync();
        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("4 changes to send");

        await HomeAsync(page);
        await BackOnlineAsync(page);
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
        await SentAsync(page);
        await page.GotoAsync(fixture.BaseUrl + "/mise/freezer");
        await Expect(stew.Locator(".item-amount")).ToHaveTextAsync("2 portions");
        await page.GotoAsync(fixture.BaseUrl + "/mise/pantry");
        await Expect(page.Locator(".pantry-item", new() { HasText = "tin" + tag })).ToHaveCountAsync(0);
        await page.GotoAsync(fixture.BaseUrl + day);
        await Expect(PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title })).ToHaveCountAsync(2); // tonight's, and breakfast
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_change_mise_refuses_says_so()
    {
        var page = await SignInAsync();
        var (title, _, _) = await PlanTonightAsync(page);
        var day = $"/mise/plan/{PlanUi.WeekOf(PlanUi.Today())}/day/{PlanUi.Today()}";
        await SavedAsync(page, day, title);
        await AwayAsync(page);
        await page.GotoAsync(fixture.BaseUrl + day);
        await PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title }).GetByRole(AriaRole.Button, new() { Name = "Cooked" }).ClickAsync();
        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");

        // Someone at home removes it first.
        var other = await fixture.SignInAsync("aubrey");
        await PlanUi.RemoveAsync(other, fixture.BaseUrl, PlanUi.Today(), title);
        await other.Context.CloseAsync();
        plannedTonight.Clear();
        await HomeAsync(page);
        await BackOnlineAsync(page);

        await Expect(page.Locator("#sync-bar [role=alert]")).ToContainTextAsync("Couldn't save “" + title + ": had it”. That's no longer there");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_removal_kept_offline_and_refused_says_why_and_what_can_be_done()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await SignInAsync();
        var (title, _, _) = await PlanTonightAsync(page);
        var (today, tomorrow) = (PlanUi.Today(), DateOnly.Parse(PlanUi.Today()).AddDays(1));
        var day = $"/mise/plan/{PlanUi.WeekOf(today)}/day/{today}";
        await SavedAsync(page, day, title);
        await AwayAsync(page);
        await page.GotoAsync(fixture.BaseUrl + day);
        await PlanUi.DayPanel(page).Locator(".entry", new() { HasText = title }).GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).ClickAsync();
        await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");

        // Someone at home plans its leftovers first.
        using var api = await fixture.ApiClientAsync("parent");
        var week = System.Text.Json.Nodes.JsonNode.Parse(await api.GetStringAsync("mise/v1/weeks/" + today, ct))!;
        var id = week["entries"]!.AsArray().Single(e => e!["recipeTitle"]!.GetValue<string>() == title)!["id"]!.GetValue<string>();
        (await api.PostAsJsonAsync("mise/v1/meal-entries", new { date = tomorrow.ToString("yyyy-MM-dd"), slot = "MEAL_SLOT_SUPPER", leftoversOfEntryId = id, servings = 1 }, ct)).EnsureSuccessStatusCode();
        await HomeAsync(page);
        await BackOnlineAsync(page);

        var said = page.Locator("#sync-bar [role=alert]");
        await Expect(said).ToContainTextAsync($"Couldn't save “Remove {title}”. {tomorrow.DayOfWeek}'s supper is its leftovers.");
        // Over nothing, and read out.
        await Expect(said).ToBeFocusedAsync();
        await Expect(said).ToBeInViewportAsync(new() { Ratio = 1 });
        await ShotAsync(page, "refused");
        await said.GetByRole(AriaRole.Link, new() { Name = "See what you can do" }).ClickAsync();
        await page.Locator("dialog[open]#remove-panel").GetByRole(AriaRole.Button, new() { Name = "Remove both" }).ClickAsync();
        await Expect(page.Locator("dialog[open]#remove-panel")).ToHaveCountAsync(0);
        Assert.DoesNotContain(title, await api.GetStringAsync("mise/v1/weeks/" + tomorrow.ToString("yyyy-MM-dd"), ct));
        plannedTonight.Clear();
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_roast_weighed_on_the_plan_opens_offline_with_it_and_a_new_weight_is_saved_on_return()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await SignInAsync();
        var title = $"Offline rib eye {Tag()}";
        // Next week (saved on the phone as this week is), away from tonight's shared slot.
        var date = DateOnly.ParseExact(PlanUi.Today(), "yyyy-MM-dd").AddDays(7).ToString("yyyy-MM-dd");
        using var api = await fixture.ApiClientAsync("parent");
        async Task<System.Text.Json.Nodes.JsonNode> ReadAsync(HttpResponseMessage r)
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            Assert.True(r.IsSuccessStatusCode, text);
            return System.Text.Json.Nodes.JsonNode.Parse(text)!;
        }

        var guide = (await ReadAsync(await api.GetAsync("mise/v1/roast-profiles", ct)))["profiles"]!.AsArray()
            .First(p => p!["name"]!.GetValue<string>().StartsWith("Beef: rolled rib eye"))!["id"]!.GetValue<string>();
        var recipeId = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", new
        {
            title, servings = 6, roastProfileId = guide, ingredients = new[] { new { name = "rib eye", quantity = 2.0, unit = "kg" } },
            method = new object[] { new { text = "Into the oven", timing = new { kind = "STEP_TIMING_KIND_ROAST_GUIDE", roastStage = "ROAST_STAGE_OVEN" } } },
        }, ct)))["id"]!.GetValue<string>();
        var meal = (await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries",
            new { date, slot = "MEAL_SLOT_DINNER", recipeId, servings = 6, weightGrams = 2900, doneness = "DONENESS_RARE" }, ct)))["id"]!.GetValue<string>();
        try
        {
            await page.EvaluateAsync("sessionStorage.removeItem('foyer.saved')"); // the plan was changed behind this phone's back
            await page.GotoAsync(fixture.BaseUrl + "/mise/recipes");
            await SavedAsync(page, "/mise/offline/data", title);
            await SavedAsync(page, "/mise/offline/recipes/" + recipeId);
            await AwayAsync(page);

            await page.GotoAsync($"{fixture.BaseUrl}/mise/recipes/{recipeId}/prep?entry={meal}&week={PlanUi.WeekOf(date)}");
            await Expect(page.Locator("#oc-kg")).ToHaveValueAsync("2.9");
            await Expect(page.Locator("#offline-cook input[name=doneness][value=DONENESS_RARE]")).ToBeCheckedAsync();
            await Expect(page.Locator("#oc-preview")).ToContainTextAsync("× 2.9 kg");

            await page.FillAsync("#oc-kg", "3.1");
            await Expect(page.Locator("#oc-preview")).ToContainTextAsync("× 3.1 kg");
            await page.ClickAsync("#oc-start");
            await Expect(page.Locator("#sync-bar summary")).ToHaveTextAsync("1 change to send");

            await HomeAsync(page);
            await BackOnlineAsync(page);
            await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
            var kept = (await ReadAsync(await api.GetAsync($"mise/v1/weeks/{date}", ct)))["entries"]!.AsArray().Single(e => e!["id"]!.GetValue<string>() == meal)!;
            Assert.Equal((3100, "DONENESS_RARE"), (kept["weightGrams"]!.GetValue<int>(), kept["doneness"]!.GetValue<string>()));
        }
        finally
        {
            await api.DeleteAsync($"mise/v1/meal-entries/{meal}", ct);
            await page.Context.CloseAsync();
        }
    }

    [Fact]
    public async Task A_roast_gets_the_same_timeline_offline_as_online()
    {
        var page = await SignInAsync();
        var title = $"Offline roast {Tag()}";
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "6");
        await page.FillAsync("#ingredients", "2.6 kg rib eye");
        await page.Locator(".recipe-advanced > summary").ClickAsync();
        await page.Locator("#roast").SelectOptionAsync(new SelectOptionValue { Label = "Beef: rolled rib eye / scotch fillet roast" });
        await StepsUi.FillAsync(page, "Rub the rib eye with salt.", "Make the gravy.");
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1:visible")).ToHaveTextAsync(title);
        var id = RecipeIdOf(page.Url);
        await SavedAsync(page, "/mise/offline/recipes/" + id);
        await SavedAsync(page, "/mise/offline/data", title);

        // Always tomorrow or later today, so never "too late".
        var serve = DateTimeOffset.UtcNow.AddHours(10 + 9).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var prep = $"{fixture.BaseUrl}/mise/recipes/{id}/prep?kg=2.6&doneness=MediumRare&when=at&serve={Uri.EscapeDataString(serve)}";
        await page.GotoAsync(prep);
        var rows = page.Locator(".cook-timeline li");
        await Expect(rows).Not.ToHaveCountAsync(0);
        var online = await rows.AllInnerTextsAsync();

        await AwayAsync(page);
        await page.GotoAsync(prep);
        await Expect(page.Locator("#offline-cook .cook-timeline")).ToHaveCountAsync(1);
        Assert.Equal(online, await rows.AllInnerTextsAsync());
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots)
            await page.Locator("#offline-cook").ScreenshotAsync(new() { Path = Path.Combine(shots, "offline-roast.png") });

        // A heavier one is worked out on the phone; a silly weight is refused.
        await page.FillAsync("#oc-kg", "4");
        await Expect(page.Locator("#oc-preview")).ToContainTextAsync("× 4 kg");
        await page.FillAsync("#oc-kg", "40");
        await Expect(page.Locator("#oc-preview")).ToContainTextAsync("Weigh it between 0.1 and 15 kg.");
        await Expect(page.Locator("#oc-start")).ToBeDisabledAsync();
        await page.Context.CloseAsync();
    }
}
