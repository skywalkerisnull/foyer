using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>3 am and no signal: the server is really stopped, and started again.</summary>
public class OfflineJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static readonly LocatorAssertionsToBeHiddenOptions Back = new() { Timeout = 25_000 };

    /// <summary>Signed in, with Today and the logging pages kept on the phone.</summary>
    /// <summary>Asked again until it's so. Not WaitForFunction, which takes a promise itself for a yes.</summary>
    private static async Task UntilAsync(IPage page, string so)
    {
        for (var tries = 0; !await IsAsync(); tries++)
        {
            Assert.True(tries < 225, "Never so: " + so);
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        async Task<bool> IsAsync()
        {
            try
            {
                return await page.EvaluateAsync<bool>(so);
            }
            catch (PlaywrightException e) when (e.Message.Contains("Execution context was destroyed", StringComparison.Ordinal))
            {
                // Asked as the page was going to another, which it does by itself once what was kept is sent. Asked again of that one.
                return false;
            }
        }
    }

    private async Task<Visit> ReadyAsync(FeedingApp app)
    {
        var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        for (var tries = 0; !await KeptAsync(); tries++)
        {
            Assert.True(tries < 225, "The pages were never kept.");
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        return visit;

        Task<bool> KeptAsync() => visit.Page.EvaluateAsync<bool>("""
            async () => {
              const kept = (await (await caches.open('foyer-pages-v1')).keys()).map(r => new URL(r.url).pathname);
              return ['today', 'log/feed', 'log/nappy', 'log/sleep', 'log/dose', 'log/measurement', 'log/event', 'log/solids', 'log/reaction'].every(p => kept.includes('/feeding/' + p));
            }
            """);
    }

    private static async Task BackAsync(FeedingApp app, Visit visit)
    {
        await app.ReturnAsync();
        await visit.Page.EvaluateAsync("() => dispatchEvent(new Event('online'))");
        await Expect(visit.Page.Locator("#offline-bar")).ToBeHiddenAsync(Back);
        visit.Away = false;
    }

    [Fact]
    public async Task A_day_asked_for_with_no_connection_is_never_taken_for_today()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        visit.Away = true;
        await app.GoAsync();
        // The form is kept, for today.
        await visit.Page.GotoAsync(app.Address + "feeding/log/solids");
        await Expect(visit.Page.Locator("input[name=date]")).ToHaveCountAsync(1);
        // From the grid, for another day: better nothing than the wrong one.
        await visit.Page.GotoAsync(app.Address + $"feeding/log/solids?food=1&date={DateTime.UtcNow.AddDays(-3):yyyy-MM-dd}");
        await Expect(visit.Page.Locator("html[data-offline]")).ToHaveCountAsync(1);
        await Expect(visit.Page.Locator("input[name=date]")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task What_was_chosen_on_the_way_is_chosen_on_the_kept_form_too()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        int egg, brunch;
        using (var api = await app.ApiAsync())
        {
            egg = (await api.FoodAsync("Egg", allergen: true)).Id;
            brunch = (await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg } } })).Id;
        }

        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + $"feeding/log/solids?meal={brunch}");
        await Expect(page.Locator($"[name=meal_ids][value='{brunch}']")).ToBeCheckedAsync();
        await Expect(page.Locator(".tray")).ToContainTextAsync("Chosen: 1");
        // Not on the phone's copy, so it can't be chosen, and that isn't left unsaid.
        await page.GotoAsync(app.Address + "feeding/log/solids?food=99999");
        await Expect(page.Locator(".sift [role=status]")).ToContainTextAsync("isn't in the list kept on this device");
        // A reaction saved without its food would leave the food among what's due.
        await page.GotoAsync(app.Address + $"feeding/log/reaction?food={egg}");
        await Expect(page.Locator($"[name=food_ids][value='{egg}']")).ToBeCheckedAsync();
        await page.GetByLabel("What did you see?").FillAsync("Hives");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Mild" }).CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await BackAsync(app, visit);
        await Expect(page.Locator("#today .waits")).ToHaveCountAsync(0);
        using var after = await app.ApiAsync();
        Assert.Equal([egg], (await after.GetAsync<ListReactionsResponse>("reactions")).Reactions.Single().FoodIds);
    }

    /// <summary>A browser can't say what's wrong with a box that's folded away: Save would do nothing, and not say why.</summary>
    [Fact]
    public async Task A_mistake_in_what_is_folded_opens_it()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await page.GotoAsync(app.Address + $"feeding/log/solids?food={egg.Id}&date={DateTime.UtcNow:yyyy-MM-dd}");
        var time = page.Locator("[name=time]");
        await page.GetByText("Add more, or change the time").ClickAsync();
        await time.FillAsync("");
        await page.GetByText("Add more, or change the time").ClickAsync();
        await Expect(time).ToBeHiddenAsync();
        visit.Away = true;
        await app.GoAsync();
        await page.EvaluateAsync("() => foyer.wentOffline()");
        await Button(page, "Save").ClickAsync();
        await Expect(time).ToBeVisibleAsync();
        Assert.NotEqual("", await time.EvaluateAsync<string>("box => box.validationMessage"));
    }

    [Fact]
    public async Task Two_feeds_logged_from_the_same_saved_page_are_two_feeds_at_their_own_times()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        foreach (var (time, amount) in (ValueTuple<string, string>[])[("00:01", "80"), ("00:02", "95")])
        {
            await page.GotoAsync(app.Address + "feeding/log/feed");
            // Not when the page was kept, but now.
            Assert.NotEqual("", await page.Locator("input[name=time]").InputValueAsync());
            await page.Locator("input[name=time]").FillAsync(time);
            await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).UncheckAsync();
            await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
            await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync(amount);
            await Button(page, "Save").ClickAsync();
            await Expect(page.Locator("#today .waits")).ToContainTextAsync($"{amount} mL");
        }

        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(2);
        await visit.LooksRightAsync("offline-390");
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        var feeds = (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds;
        Assert.Equal([95, 80], feeds.Select(f => f.FormulaMl));
        await Expect(page.Locator("#today .waits")).ToHaveCountAsync(0);
        await Expect(page.Locator("#today")).ToContainTextAsync("175 mL");
    }

    [Fact]
    public async Task Signing_out_leaves_nothing_of_the_baby_on_the_phone()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync()) await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 85 });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        // Something is waiting to be sent, and is let go of.
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/nappy");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Small" }).First.CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        Assert.NotEmpty(await LeftAsync());
        // With when Save was pressed: sent later, it still wakes them as it would have (SleepTests).
        Assert.True(await page.EvaluateAsync<bool>("() => Math.abs(Date.now() - Date.parse(foyer.field(foyer.waiting()[0], 'pressed'))) < 60000"));
        page.Dialog += (_, asked) => _ = asked.AcceptAsync();
        await page.EvaluateAsync("() => document.querySelector('form[action=\"/signout\"]').requestSubmit()");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        // An address that says nothing of anyone, to look at what's kept from.
        await app.ReturnAsync();
        await page.GotoAsync(app.Address + "health/live");
        Assert.Empty(await LeftAsync());

        Task<string[]> LeftAsync() => page.EvaluateAsync<string[]>("""
            async () => {
              const left = Object.entries(localStorage).filter(([k, v]) => /feeding/.test(k + v)).map(([k]) => 'stored ' + k);
              for (const name of await caches.keys()) for (const r of await (await caches.open(name)).keys()) if (/^\/feeding\/(?!_assets)/.test(new URL(r.url).pathname)) left.push(name + ' ' + r.url);
              for (const d of await indexedDB.databases()) left.push('database ' + d.name);
              return left;
            }
            """);
    }

    [Fact]
    public async Task A_medicine_given_offline_is_no_longer_said_to_be_free_to_give()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync()) await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/dose");
        // Someone else may have given it since.
        await Expect(page.Locator("[data-medicine]")).ToContainTextAsync("As of ");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today [data-medicine]")).ToContainTextAsync("Given at");
        await Expect(page.Locator("#today")).Not.ToContainTextAsync("May be given now");
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Expect(page.Locator("[data-medicine]")).ToContainTextAsync("Given at");
        await BackAsync(app, visit);
        using var after = await app.ApiAsync();
        Assert.Single((await after.GetAsync<ListDosesResponse>("doses")).Doses);
    }

    [Fact]
    public async Task What_waits_for_one_child_isnt_among_anothers_records()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var second = await TwoAsync(app);

        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        // The form is the first's, by its address, and what's looked at before and after is the second's.
        await page.GotoAsync(app.Address + $"feeding/today?baby={second}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GotoAsync(app.Address + "feeding/today", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await UntilAsync(page, $"async () => (await (await (await caches.open('foyer-pages-v1')).match('/feeding/today')).text()).includes('data-baby=\"{second}\"')");
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/dose?baby=1");
        Assert.Equal("1", await page.Locator("#main form [name=baby]").First.InputValueAsync());
        await page.Locator("input[name=time]").FillAsync("00:01");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", "1");
        await page.GotoAsync(app.Address + $"feeding/today?baby={second}");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{second}");
        // The bar over every page has it, and says whose it is. The other's records don't.
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Wren: Panadol 00:01");
        await Expect(page.Locator("#today [data-medicine]")).ToContainTextAsync("As of ");
        await Expect(page.Locator("#today .waits")).ToHaveCountAsync(0);
        await BackAsync(app, visit);
        using var after = await app.ApiAsync();
        Assert.Single((await after.GetAsync<ListDosesResponse>("doses?baby_id=1")).Doses);
        Assert.Empty((await after.GetAsync<ListDosesResponse>($"doses?baby_id={second}")).Doses);
        // Sent meanwhile, and still the child they were looking at.
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{second}");
    }

    [Fact]
    public async Task A_kept_form_still_says_everyone_it_saves_for()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await TwoAsync(app);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await UntilAsync(page, "async () => !!(await (await caches.open('foyer-pages-v1')).match('/feeding/log/solids?baby=1'))");
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/solids?baby=1");
        await Expect(page.Locator("button.saves")).ToHaveTextAsync("Save for Wren");
        await page.Locator("#also-for").GetByLabel("Jay").CheckAsync();
        await Expect(page.Locator("button.saves")).ToHaveTextAsync("Save for Wren and Jay");
    }

    private static async Task<int> TwoAsync(FeedingApp app)
    {
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var second = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        // Nobody is offered a medicine till it's said they have it.
        await api.PutAsync<Medicine>($"medicines/{medicine.Id}?baby_id={second}", medicine);
        return second;
    }

    [Fact]
    public async Task Each_childs_pages_are_kept_and_what_waits_is_theirs()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var second = await TwoAsync(app);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await UntilAsync(page, $"async () => {{ const kept = await caches.open('foyer-pages-v1'); return (await Promise.all([1, {second}].flatMap(b => ['today', 'log', 'log/feed', 'log/dose', 'log/solids', 'log/reaction'].map(p => kept.match(`/feeding/${{p}}?baby=${{b}}`))))).every(Boolean); }}");
        // Keeping them wasn't someone looking at them.
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", "1");
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + $"feeding/log/dose?baby={second}");
        await Expect(page.Locator("nav.kids [aria-current]")).ToHaveTextAsync("Jay");
        await Expect(page.Locator("header .kid-said b")).ToHaveTextAsync("Jay");
        Assert.Equal($"{second}", await page.Locator("#main form [name=baby]").First.InputValueAsync());
        await visit.LooksRightAsync("offline-jay-390");
        await Button(page, "Save").ClickAsync();
        // Back to the child it was given to, and not to whoever was looked at last when Today was kept.
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{second}");
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await Expect(page.Locator("#today .waits")).ToContainTextAsync("Jay: Panadol");
        // The plus has no child in its address, and is for the page's.
        await page.Locator("nav.tabs a.plus").ClickAsync();
        await Expect(page.Locator("nav.kids [aria-current]")).ToHaveTextAsync("Jay");
        // To the other, with no connection.
        await ChooseAsync(page, "Wren");
        await Expect(page.Locator("nav.kids [aria-current]")).ToHaveTextAsync("Wren");
        await page.GotoAsync(app.Address + "feeding/today?baby=1");
        await Expect(page.Locator("#today .waits")).ToHaveCountAsync(0);
        await Expect(page.Locator("#today [data-medicine]")).Not.ToContainTextAsync("Given at");
        // A page that isn't kept isn't another's instead.
        await page.GotoAsync(app.Address + "feeding/log/dose?baby=99");
        await Expect(page.Locator("html[data-offline]")).ToHaveCountAsync(1);
        await Expect(page.Locator("form [name=baby]")).ToHaveCountAsync(0);
        await BackAsync(app, visit);
        using var after = await app.ApiAsync();
        Assert.Empty((await after.GetAsync<ListDosesResponse>("doses?baby_id=1")).Doses);
        Assert.Single((await after.GetAsync<ListDosesResponse>($"doses?baby_id={second}")).Doses);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task One_kept_until_its_kind_was_turned_off_says_so_and_goes_once_its_on_again(bool household)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var second = await TwoAsync(app);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await page.GotoAsync(app.Address + $"feeding/log/nappy?baby={second}");
        await app.TurnAsync(Feeding.Module.Switches.Nappies, false, household ? null : second);
        visit.Away = true;
        await app.GoAsync();
        await page.Locator("#main input[name=wet][value='2']").CheckAsync(new() { Force = true });
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Jay: Nappy");
        await BackAsync(app, visit);
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Nappies is turned off", new() { Timeout = 20_000 });
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Jay: Nappy");
        await visit.LooksRightAsync($"features-kept-{(household ? "home" : "child")}-390");
        using var api = await app.ApiAsync();
        await app.TurnAsync(Feeding.Module.Switches.Nappies, true, household ? null : second);
        await page.GotoAsync(app.Address + $"feeding/today?baby={second}");
        await UntilAsync(page, "() => !JSON.parse(localStorage.getItem('foyer.outbox') ?? '[]').length");
        Assert.Single((await api.GetAsync<ListNappiesResponse>($"nappies?baby_id={second}")).Nappies);
        Assert.Empty((await api.GetAsync<ListNappiesResponse>("nappies?baby_id=1")).Nappies);
    }

    /// <summary>With the one it's off for being the last looked at, which is whose the pages with no child in their address are.</summary>
    [Fact]
    public async Task Whats_off_for_one_child_isnt_kept_for_them_and_still_is_for_the_other()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var second = await TwoAsync(app);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        string Kept(int baby, string kind) => $"!!(await kept.match('/feeding/log/{kind}?baby={baby}'))";
        await UntilAsync(page, $"async () => {{ const kept = await caches.open('foyer-pages-v1'); return {Kept(1, "solids")} && {Kept(second, "solids")}; }}");
        await app.TurnAsync(Feeding.Module.Switches.Solids, false, second);
        await page.GotoAsync(app.Address + $"feeding/today?baby={second}");
        // As js/offline.js says it, more than once: the first clears away, and the next must put nothing back and take nothing more. After each, the other's are still there: that may be the last with a connection.
        for (var i = 0; i < 3; i++)
        {
            await page.EvaluateAsync("async () => (await navigator.serviceWorker.ready).active.postMessage('save')");
            await Task.Delay(2500, TestContext.Current.CancellationToken);
            Assert.True(await page.EvaluateAsync<bool>($"async () => {{ const kept = await caches.open('foyer-pages-v1'); return {Kept(1, "solids")} && {Kept(1, "reaction")}; }}"), $"after {i + 1}");
        }

        await UntilAsync(page, $"async () => {{ const kept = await caches.open('foyer-pages-v1'); return {Kept(1, "solids")} && {Kept(1, "reaction")} && {Kept(second, "feed")} && !{Kept(second, "solids")} && !{Kept(second, "reaction")}; }}");
        // The way to the other's is to one that's there.
        await page.GotoAsync(app.Address + "feeding/log/solids?baby=1");
        await ChooseAsync(page, "Jay");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{second}");

        // With no signal the other's open, as theirs, and there's none for the one it's off for.
        visit.Away = true;
        await app.GoAsync();
        foreach (var kind in (string[])["solids", "reaction"])
        {
            await page.GotoAsync(app.Address + $"feeding/log/{kind}?baby=1");
            await Expect(page.Locator("nav.kids [aria-current]")).ToHaveTextAsync("Wren");
            Assert.Equal("1", await page.Locator("#main form [name=baby]").First.InputValueAsync());
            await page.GotoAsync(app.Address + $"feeding/log/{kind}?baby={second}");
            await Expect(page.Locator("html[data-offline]")).ToHaveCountAsync(1);
            await Expect(page.Locator("form [name=baby]")).ToHaveCountAsync(0);
        }
    }

    /// <summary>The tabs say no child. What's kept under their address is whoever's it was when it was kept, and that isn't anyone choosing.</summary>
    [Fact]
    public async Task With_no_signal_a_tab_goes_to_the_child_last_looked_at_or_to_nobody()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var second = await TwoAsync(app);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await UntilAsync(page, $"async () => {{ const kept = await caches.open('foyer-pages-v1'); return !!(await kept.match('/feeding/today?baby={second}')) && !!(await kept.match('/feeding/today?baby=1')) && !!(await kept.match('/feeding/log/dose?baby={second}')) && (await (await kept.match('/feeding/today'))?.text() ?? '').includes('data-baby=\"1\"'); }}");
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + $"feeding/today?baby={second}");
        await Expect(page.Locator("#today")).ToHaveAttributeAsync("data-baby", $"{second}");
        // By its address, as from Foyer's own Home, and by the tab.
        foreach (var plain in (string[])["feeding/today", "feeding/log/dose"])
        {
            await page.GotoAsync(app.Address + plain);
            await page.WaitForURLAsync(app.Address + plain + $"?baby={second}");
            await Expect(page.Locator("nav.kids [aria-current]")).ToHaveTextAsync("Jay");
        }

        // Theirs isn't there: nobody's, and never the other's in its place.
        await page.EvaluateAsync($"async () => (await caches.open('foyer-pages-v1')).delete('/feeding/today?baby={second}')");
        await page.GotoAsync(app.Address + "feeding/today");
        await page.WaitForURLAsync(app.Address + $"feeding/today?baby={second}");
        await Expect(page.Locator("html[data-offline]")).ToHaveCountAsync(1);
        await Expect(page.Locator("#today")).ToHaveCountAsync(0);
    }

    /// <summary>A meal kept for one, and then the reaction to it: never on a form that's another's.</summary>
    [Fact]
    public async Task On_from_a_meal_to_its_reaction_stays_with_the_child()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        var second = await TwoAsync(app);
        using (var api = await app.ApiAsync()) await api.PostAsync<Food>($"foods?baby_id={second}", new Food { Name = "Egg", Tier = FoodTier.Ingredient });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await UntilAsync(page, $"async () => !!(await (await caches.open('foyer-pages-v1')).match('/feeding/log/reaction?baby={second}'))");
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + $"feeding/log/solids?baby={second}");
        await page.Locator("[name=food_ids]").First.CheckAsync(new() { Force = true });
        await page.Locator("#main button[name=then]").ClickAsync();
        await Expect(page.Locator(".kept-meal")).ToBeVisibleAsync();
        await Expect(page.Locator("nav.kids [aria-current]")).ToHaveTextAsync("Jay");
        Assert.Equal($"{second}", await page.Locator("#main form [name=baby]").First.InputValueAsync());
    }

    /// <summary>Kept while there was one child, it says nothing of whose it is. By the time it's opened there may be another it could be taken for.</summary>
    [Fact]
    public async Task A_form_kept_before_there_was_a_second_child_says_whose_it_is()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync())
        {
            await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
            await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        }

        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        // Added on another phone. This one hears of it by opening a page, and keeps the rest again only later.
        int second;
        using (var api = await app.ApiAsync()) second = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("nav.kids a")).ToHaveCountAsync(2);
        Assert.DoesNotContain("data-children", await page.EvaluateAsync<string>("async () => (await (await caches.open('foyer-pages-v1')).match('/feeding/log/dose')).text()"), StringComparison.Ordinal);
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Expect(page.Locator("#main .head .lead")).ToHaveTextAsync("Wren");
        Assert.Equal("1", await page.Locator("#main form [name=baby]").First.InputValueAsync());
        await visit.LooksRightAsync("offline-kept-before-390");
        // Never for the one it wasn't kept for.
        await page.GotoAsync(app.Address + $"feeding/log/dose?baby={second}");
        await Expect(page.Locator("html[data-offline]")).ToHaveCountAsync(1);
        await Expect(page.Locator("form [name=baby]")).ToHaveCountAsync(0);
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Wren: Panadol");
        // One that nobody here can name offers nothing.
        await page.EvaluateAsync("() => localStorage.setItem('feeding.children', JSON.stringify({ 8: 'Jay', 9: 'Ash' }))");
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Expect(page.Locator("#main .wrong")).ToContainTextAsync("can't say whose it is");
        await Expect(page.Locator("#main form")).ToHaveCountAsync(0);
        await BackAsync(app, visit);
        using var after = await app.ApiAsync();
        Assert.Single((await after.GetAsync<ListDosesResponse>("doses?baby_id=1")).Doses);
        Assert.Empty((await after.GetAsync<ListDosesResponse>($"doses?baby_id={second}")).Doses);
    }

    [Fact]
    public async Task With_one_child_a_kept_page_names_only_them()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync()) await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        await using var visit = await ReadyAsync(app);
        visit.Away = true;
        await app.GoAsync();
        await visit.Page.GotoAsync(app.Address + "feeding/log/nappy");
        await Expect(visit.Page.Locator("#main form")).ToHaveCountAsync(1);
        // The one child is named, and it's the one the form is for.
        await Expect(visit.Page.Locator("header .kid-said b")).ToHaveTextAsync("Wren");
        Assert.Equal("1", await visit.Page.Locator("#main form [name=baby]").First.InputValueAsync());
    }

    [Fact]
    public async Task A_dose_sent_later_is_recorded_and_said_to_be_early()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        int id;
        using (var api = await app.ApiAsync()) id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true })).Id;
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        // The other parent, meanwhile.
        using (var api = await app.ApiAsync()) await api.PostAsync<Dose>("doses", new Dose { MedicineId = id });
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await BackAsync(app, visit);
        await Expect(page.Locator("#late-doses")).ToContainTextAsync("is recorded, but check it");
        await page.Locator("#late-doses button").ClickAsync();
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        await Expect(page.Locator("#late-doses")).ToHaveCountAsync(0);
        using var after = await app.ApiAsync();
        Assert.Equal(2, (await after.GetAsync<ListDosesResponse>("doses")).Doses.Count);
    }

    /// <summary>The panel over Today, and no other page opened before the signal is back.</summary>
    [Fact]
    public async Task One_from_a_panel_still_open_is_said_to_be_early_too()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        int id;
        using (var api = await app.ApiAsync()) id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true })).Id;
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/today");
        await page.Locator("#main a[data-panel][href^='/feeding/log/dose']").First.ClickAsync();
        await Expect(page.Locator("#log form")).ToBeVisibleAsync();
        visit.Away = true;
        using (var api = await app.ApiAsync()) await api.PostAsync<Dose>("doses", new Dose { MedicineId = id });
        await app.GoAsync();
        var radio = page.Locator("#log input[name=medicine_id]");
        if (!await radio.IsCheckedAsync()) await page.Locator("#log label:has(input[name=medicine_id])").ClickAsync();
        await Button(page.Locator("#log"), "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1, new() { Timeout = 20_000 });
        await BackAsync(app, visit);
        await Expect(page.Locator("#late-doses")).ToContainTextAsync("is recorded, but check it");
    }

    [Fact]
    public async Task Vitamin_d_on_a_feed_sent_later_is_said_to_be_early()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        int id;
        using (var api = await app.ApiAsync()) id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true })).Id;
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        using (var api = await app.ApiAsync()) await api.PostAsync<Dose>("doses", new Dose { MedicineId = id });
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/feed");
        // It has been given since this page was kept, by someone else.
        await Expect(page.Locator("#vitamin-d-now")).ToContainTextAsync("It may have been since");
        await page.GetByText("Vitamin D given").ClickAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await BackAsync(app, visit);
        await Expect(page.Locator("#late-doses")).ToContainTextAsync("Vitamin D at");
        using var after = await app.ApiAsync();
        Assert.True(Assert.Single((await after.GetAsync<ListFeedsResponse>("feeds")).Feeds).VitaminD);
    }

    [Fact]
    public async Task What_cant_be_saved_is_said_while_it_can_be_put_right()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).UncheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page).ToHaveURLAsync(app.Address + "feeding/log/feed");
        Assert.Equal(0, await page.EvaluateAsync<int>("() => foyer.waiting().length"));
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await BackAsync(app, visit);
    }

    [Fact]
    public async Task Signal_lost_with_the_panel_open_keeps_what_was_typed()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        await OpenAsync(page, "Nappy");
        await page.GetByLabel("Notes").FillAsync("In the dark");
        await page.Locator("input[name=wet][value='2']").CheckAsync(new() { Force = true });
        visit.Away = true;
        await app.GoAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        // And another, by its page: a panel can't be fetched.
        await page.Locator(".quick a", new() { HasText = "Feed" }).First.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Log a feed" })).ToBeVisibleAsync();
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        Assert.Equal("In the dark", Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies).Notes);
    }

    [Fact]
    public async Task How_long_ago_is_right_on_a_page_kept_hours_before()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync()) await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(1), Breast = true });
        await using var visit = await ReadyAsync(app);
        visit.Away = true;
        await app.GoAsync();
        await visit.Page.Context.Clock.InstallAsync(new() { TimeDate = DateTime.UtcNow.AddHours(7) });
        await visit.Page.GotoAsync(app.Address + "feeding/today");
        await Expect(visit.Page.Locator("#live-last .nt time").First).ToContainTextAsync("8h");
        // By now it was only never timed.
        await Expect(visit.Page.GetByText("Still feeding")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Once_a_dose_is_sent_no_kept_page_offers_it_again()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var api = await app.ApiAsync()) await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today [data-medicine]")).ToContainTextAsync("Given at");
        await BackAsync(app, visit);
        await Expect(page.Locator("#today [data-medicine]")).ToContainTextAsync("Wait until", new() { Timeout = 15_000 });
        await Task.Delay(8000, TestContext.Current.CancellationToken);
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/dose");
        await Expect(page.Locator("#offline-bar")).ToBeVisibleAsync();
        await Expect(page.Locator("[data-medicine]")).ToContainTextAsync("wait until");
    }

    [Fact]
    public async Task A_form_still_open_when_the_signal_returns_keeps_its_time()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("8o");
        await page.Locator("input[name=time]").FillAsync("00:01");
        // Still typing, so the page isn't loaded again.
        await page.GetByLabel("Notes").FillAsync("typing");
        await BackAsync(app, visit);
        await Button(page, "Save combo feed").ClickAsync();
        await Expect(page.Locator("#formula_ml-error")).ToContainTextAsync("whole number");
        await Expect(page.Locator("input[name=time]")).ToHaveValueAsync("00:01");
    }

    [Fact]
    public async Task A_signal_too_weak_to_answer_opens_the_kept_page()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        // Connected, but nothing comes back.
        var held = new TaskCompletionSource();
        await page.RouteAsync("**/feeding/log/*/panel*", async route => { await held.Task; await route.AbortAsync(); });
        await OpenAsync(page, "Feed");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Log a feed", Level = 1 })).ToBeVisibleAsync(new() { Timeout = 9000 });
        held.SetResult();
    }

    [Fact]
    public async Task A_box_that_isnt_shown_doesnt_stop_a_save()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("8o");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).UncheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Vitamin D given" }).CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        // And it isn't given twice for want of being told.
        await Expect(page.Locator("#today .sums")).ToContainTextAsync("Given, not sent yet");
        await page.GotoAsync(app.Address + "feeding/log/feed");
        await Expect(page.Locator("#vitamin-d-now")).ToHaveTextAsync("Already given today, on this phone");
    }

    [Fact]
    public async Task One_that_is_refused_later_is_said()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        Sleep first;
        using (var api = await app.ApiAsync()) first = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        // The other parent, on another phone.
        using (var api = await app.ApiAsync()) await api.PostAsync<Sleep>($"sleeps/{first.Id}:end?end_time={Rest.Ago(4).ToDateTime():yyyy-MM-ddTHH:mm:ssZ}");
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await page.Locator("form:has([name=ended]) button").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await app.ReturnAsync();
        await page.EvaluateAsync("() => dispatchEvent(new Event('online'))");
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("had already ended", new() { Timeout = 25_000 });
        visit.Away = false;
    }

    /// <summary>Saved, so it isn't said to have failed, and the way to put the other end back is beside it.</summary>
    [Fact]
    public async Task An_end_that_another_took_the_place_of_is_said_with_the_way_to_put_it_back()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        Sleep first;
        using (var api = await app.ApiAsync()) first = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        // The other parent, told to an assistant with the feed.
        using (var api = await app.ApiAsync())
        {
            await api.PostAsync<Sleep>($"sleeps/{first.Id}:end?end_time={Rest.Ago(1).ToDateTime():yyyy-MM-ddTHH:mm:ssZ}");
            await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1.03) });
        }

        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await page.Locator("form:has([name=ended]) button").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await app.ReturnAsync();
        await page.EvaluateAsync("() => dispatchEvent(new Event('online'))");
        var bar = page.Locator("#sync-bar");
        await Expect(bar).ToContainTextAsync("before.", new() { Timeout = 25_000 });
        await Expect(bar).ToContainTextAsync("It said");
        await Expect(bar).Not.ToContainTextAsync("Couldn't save");
        visit.Away = false;
        await Expect(page.Locator("#offline-bar")).ToBeHiddenAsync(Back);
        await bar.GetByRole(AriaRole.Link, new() { Name = "Change it" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($"/feeding/timeline/sleep/{first.Id}"));
        await page.Locator("#sync-bar").GetByRole(AriaRole.Button, new() { Name = "OK" }).ClickAsync();
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
    }

    /// <summary>The words are shown and the change has left the queue, whatever the address beside them is. No link leads off the site.</summary>
    [Theory, InlineData("/.//evil.example/x", true), InlineData("https://evil.example/x", false), InlineData("//evil.example/x", false), InlineData("javascript:alert(1)", false), InlineData("http://[", false)]
    public async Task An_address_beside_what_is_said_never_leads_elsewhere_or_holds_up_the_queue(string to, bool link)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await Button(page, "Asleep").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        // As if Foyer had answered so. Its own answers never have such an address.
        await page.EvaluateAsync("""
            to => {
              const real = window.fetch;
              window.fetch = async (url, options) => {
                const answer = await real(url, options);
                if (options?.method === 'POST' && String(url).includes('/log/sleep')) Object.defineProperty(answer, 'url', { value: `${location.origin}/feeding/today?${new URLSearchParams({ said: 'Awake at 14:20.', to })}` });
                return answer;
              };
            }
            """, to);
        await app.ReturnAsync();
        await page.EvaluateAsync("() => dispatchEvent(new Event('online'))");
        var bar = page.Locator("#sync-bar");
        await Expect(bar).ToContainTextAsync("Awake at 14:20.", new() { Timeout = 25_000 });
        await Expect(bar.Locator("summary")).ToHaveCountAsync(0);
        await Expect(bar.GetByRole(AriaRole.Link)).ToHaveCountAsync(link ? 1 : 0);
        // The whole of it, or it would lead to evil.example.
        if (link) await Expect(bar.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", app.Address + to[3..]);
        // Nothing waits, and a script from before this knows nothing of it. Waited for, as the kept page makes way for the real one about now.
        await page.WaitForFunctionAsync("() => window.foyer?.waiting?.().length === 0 && localStorage.getItem('foyer.problems') === null");
        visit.Away = false;
    }

    [Fact]
    public async Task A_measurement_waits_too()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/measurement");
        var weight = page.GetByLabel("Weight, kg", new() { Exact = true });
        await weight.FillAsync("7800");
        await Button(page, "Save").ClickAsync();
        // Said now, not when it's sent.
        Assert.Equal("Use 0.3 to 40 kg.", await weight.EvaluateAsync<string>("box => box.validationMessage"));
        await weight.FillAsync("7,85");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToContainTextAsync("7,85 kg");
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        Assert.Equal(7.85, Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements).WeightKg);
    }

    [Fact]
    public async Task What_was_said_of_a_temperature_waits_with_it()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/measurement");
        await page.GetByRole(AriaRole.Button, new() { Name = "Temperature", Exact = true }).ClickAsync();
        await page.GetByLabel("Temperature, °C", new() { Exact = true }).FillAsync("37.1");
        await page.GetByText("How warm the room was").ClickAsync();
        var room = page.GetByLabel("Room, °C", new() { Exact = true });
        await room.FillAsync("72");
        await Button(page, "Save").ClickAsync();
        Assert.Equal("Use 0 to 50 °C.", await room.EvaluateAsync<string>("box => box.validationMessage"));
        await room.FillAsync("21,5");
        await page.GetByLabel("Temperature, °C", new() { Exact = true }).FillAsync("");
        await Button(page, "Save").ClickAsync();
        Assert.Equal("Enter the baby's temperature too, or clear the room's.", await page.GetByLabel("Temperature, °C", new() { Exact = true }).EvaluateAsync<string>("box => box.validationMessage"));
        await page.GetByLabel("Temperature, °C", new() { Exact = true }).FillAsync("37.1");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToContainTextAsync("37.1 °C");
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        Assert.Equal((37.1, 21.5), Assert.Single((await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements) is var made ? (made.TemperatureC, made.RoomTemperatureC) : default);
    }

    [Fact]
    public async Task Solids_and_a_reaction_wait_too()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        foreach (var name in (string[])["Egg", "Pear"]) await api.FoodAsync(name);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/solids");
        await Button(page, "Save").ClickAsync();
        Assert.Equal("Choose what was eaten.", await page.GetByLabel("Something new").EvaluateAsync<string>("box => box.validationMessage"));
        // Finding one works as well.
        await page.GetByRole(AriaRole.Searchbox).FillAsync("pear");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Pear" }).CheckAsync();
        await page.GetByRole(AriaRole.Searchbox).FillAsync("");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Egg", Exact = true }).CheckAsync();
        await page.GetByLabel("Something new").FillAsync("Kiwi");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToContainTextAsync("Egg, Pear, Kiwi");

        await page.GotoAsync(app.Address + "feeding/log/reaction");
        await page.GetByLabel("What did you see?").FillAsync("Hives");
        await Button(page, "Save").ClickAsync();
        Assert.Equal("Say how bad it was.", await page.Locator("[name=severity]").First.EvaluateAsync<string>("box => box.validationMessage"));
        await page.GetByRole(AriaRole.Radio, new() { Name = "Mild" }).CheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Egg", Exact = true }).CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(2);
        await BackAsync(app, visit);
        using var after = await app.ApiAsync();
        Assert.Equal(["Egg", "Kiwi", "Pear"], (await after.GetAsync<ListFoodsResponse>("foods")).Foods.Where(f => f.TimesGiven == 1).Select(f => f.Name));
        Assert.Equal(["Egg"], Assert.Single((await after.GetAsync<ListReactionsResponse>("reactions")).Reactions).Foods.Select(f => f.Name));
    }

    [Fact]
    public async Task Kept_for_two_children_it_says_both_and_is_recorded_for_both()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        int jay;
        using (var before = await app.ApiAsync())
        {
            await before.FoodAsync("Pear");
            await before.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
            jay = (await before.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        }

        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/solids");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Pear" }).CheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Jay" }).CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToContainTextAsync("Wren and Jay: Pear");
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        foreach (var baby in (int[])[1, jay])
            Assert.Equal("Pear", Assert.Single((await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&baby_id={baby}")).Servings).Name);
    }

    [Fact]
    public async Task A_night_of_sleeps_with_no_signal_is_a_night_of_sleeps()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        // Kept while awake: asleep, awake, asleep again.
        foreach (var (press, next) in (ValueTuple<string, string>[])[("Asleep", "Awake now"), ("Awake now", "Asleep"), ("Asleep", "Awake now")])
        {
            await page.GotoAsync(app.Address + "feeding/log/sleep");
            await Expect(Button(page, next)).ToHaveCountAsync(0);
            await Button(page, press).ClickAsync();
            await Expect(page).ToHaveURLAsync(app.Address + "feeding/today");
        }

        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(3);
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await Expect(page.Locator(".lead")).ToContainTextAsync("Asleep since");
        await BackAsync(app, visit);
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await Expect(page.Locator("main .btn.p", new() { HasText = "Awake now, save" })).ToBeVisibleAsync();
        Assert.Equal(0, await page.EvaluateAsync<int>("() => foyer.waiting().length"));
    }

    /// <summary>It ends the sleep when it's sent, and the phone still says asleep.</summary>
    [Fact]
    public async Task A_feed_kept_while_they_sleep_says_what_it_will_do()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using (var before = await app.ApiAsync()) await before.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(2) });
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await Expect(page.Locator("main .btn.p", new() { HasText = "Awake now" })).ToBeVisibleAsync();
        await Expect(page.Locator(".will-wake")).ToHaveCountAsync(0);
        await page.GotoAsync(app.Address + "feeding/log/feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await page.GotoAsync(app.Address + "feeding/log/sleep");
        await Expect(page.Locator(".will-wake")).ToContainTextAsync("The feed kept on this phone ends this sleep at");
        await Expect(page.Locator(".will-wake")).ToContainTextAsync("press Awake now when they wake");
        await page.Locator("main .btn.p", new() { HasText = "Awake now" }).ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(2);
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        Assert.NotNull(Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps).EndTime);
    }

    [Fact]
    public async Task Going_back_after_saving_and_saving_again_is_another_record()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await ReadyAsync(app);
        var page = visit.Page;
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/nappy");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Small" }).First.CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await page.GoBackAsync();
        // This browser loads it again. A phone's shows it as it was left, and says so with this event.
        var id = await page.Locator("form [name=client_id]").First.InputValueAsync();
        await page.EvaluateAsync("() => dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }))");
        Assert.NotEqual(id, await page.Locator("form [name=client_id]").First.InputValueAsync());
        await page.GetByRole(AriaRole.Radio, new() { Name = "Large" }).First.CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(2);
        Assert.Equal(2, await page.EvaluateAsync<int>("() => new Set(foyer.waiting().map(change => foyer.field(change, 'client_id'))).size"));
        await BackAsync(app, visit);
        using var api = await app.ApiAsync();
        Assert.Equal(2, (await api.GetAsync<ListNappiesResponse>("nappies")).Nappies.Count);
    }
}
