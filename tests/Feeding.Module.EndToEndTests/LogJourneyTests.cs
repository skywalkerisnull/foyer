using Foyer.Tests;
using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>With scripts or without, on a phone or a desktop, dark or light. Each journey is a class of its own, so they run side by side.</summary>
public abstract class Journey(Containers containers, Browsers browsers)
{
    protected Containers Containers => containers;
    protected Browsers Browsers => browsers;

    public static TheoryData<bool, int, bool> Ways => new() { { true, 390, true }, { false, 390, false }, { true, 1280, false }, { false, 1280, true } };

    protected static string Named(string what, bool script, int width) => $"{what}-{width}-{(script ? "js" : "plain")}";
    /// <summary>On a phone they're under More.</summary>
    protected static async Task ToChartsAsync(IPage page, int width)
    {
        var tabs = page.Locator("nav.tabs");
        if (width < 800) await tabs.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await (width < 800 ? page.Locator("main") : tabs).GetByRole(AriaRole.Link, new() { Name = "Charts" }).ClickAsync();
    }

    /// <summary>"Save" is the button that saves, which goes on to say what: "Save feed".</summary>
    /// <summary>To another child's page, from the top bar: a tab where there's room for them, or else the list.</summary>
    protected static async Task ChooseAsync(IPage page, string name)
    {
        var tab = page.Locator($"header .kid-tabs a[title='{name}']");
        if (await tab.IsVisibleAsync()) await tab.ClickAsync();
        else
        {
            // Left open by a press that went nowhere.
            if (!await page.Locator("header .kid-menu .kid-go").IsVisibleAsync()) await page.Locator("header summary.kid-now").ClickAsync();
            await page.Locator("header .kid-menu .kid-go a", new() { HasText = name }).ClickAsync();
        }
    }

    protected static ILocator Button(IPage page, string name) => Button(page.Locator("main"), name);
    protected static ILocator Button(ILocator within, string name) =>
        name == "Save" ? within.GetByRole(AriaRole.Button, new() { NameRegex = new("^Save( changes)?( [a-z]+| for .+)?$") }) : within.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    /// <summary>A box that asks whether to save it anyway takes no press for the moment after it comes up.</summary>
    protected static async Task YesAsync(ILocator box)
    {
        await box.WaitForAsync();
        await box.Page.WaitForTimeoutAsync(1_000);
        await box.CheckAsync();
    }

    protected static Task OpenAsync(IPage page, string name) => page.Locator(".quick").GetByRole(AriaRole.Link, new() { Name = name }).ClickAsync();
}

public class LogFeedJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Fact]
    public async Task A_refused_form_goes_to_the_first_thing_wrong()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, true, Landing.Width, false);
        var page = visit.Page;
        await page.SetViewportSizeAsync(Landing.Width, Landing.Height);
        await page.GotoAsync(app.Address + "feeding/medicines/new");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#name-error")).Not.ToBeEmptyAsync();
        await page.LandsOnAsync("#name");
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Logging_a_feed(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await visit.LooksRightAsync(Named("empty", script, width));
        if (script) await page.EvaluateAsync("window.same = true");
        await OpenAsync(page, "Feed");
        // Only the boxes for what's ticked.
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).UncheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await Expect(page.GetByLabel("Minutes at the breast", new() { Exact = true })).ToBeHiddenAsync();
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("lots");
        await page.GetByLabel("Notes").FillAsync("Sleepy");
        await visit.LooksRightAsync(Named("feed", script, width));
        await Button(page, "Save").ClickAsync();

        await Expect(page.Locator("#formula_ml-error")).ToHaveTextAsync("Enter a whole number.");
        await Expect(page.GetByLabel("Notes")).ToHaveValueAsync("Sleepy");
        if (script) await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToBeFocusedAsync();
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("95");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .head")).ToContainTextAsync("Formula 95 mL");
        await Expect(page).ToHaveURLAsync(app.Address + (script ? "feeding/today" : "feeding/today?done=logged-feed"));
        // With scripts it all happened on the page.
        if (script) Assert.True(await page.EvaluateAsync<bool>("window.same === true"));
        await visit.LooksRightAsync(Named("fed", script, width));
    }
}

public class LogAgainJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, InlineData(true), InlineData(false)]
    public async Task Going_back_to_the_form_and_saving_another_makes_another(bool script)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, script, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/feed");
        foreach (var minutes in (string[])["5", "15"])
        {
            await page.GetByLabel("Minutes at the breast", new() { Exact = true }).FillAsync(minutes);
            await Button(page, "Save").ClickAsync();
            await Expect(page.Locator("#today")).ToContainTextAsync(minutes == "5" ? "5 min" : "15 min");
            if (minutes == "5") await page.GoBackAsync();
        }

        using var api = await app.ApiAsync();
        Assert.Equal([5, 15], (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds.Select(f => f.BreastMinutes).Order());
    }
}

public class LogSleepJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Starting_and_ending_a_sleep(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await OpenAsync(page, "Sleep");
        await page.GetByText("Add one that's over").ClickAsync();
        await Expect(page.GetByLabel("Woke: time")).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("sleep", script, width));
        await Button(page, "Asleep").ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("Asleep [01]m"));
        await OpenAsync(page, "Awake");
        await Button(page, "Awake now, save 0m").Or(Button(page, "Awake now, save 1m")).ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("Awake 0m");
    }
}

public class GiveDoseJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task A_dose_too_soon_says_so_in_words_and_a_shape(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GetByRole(AriaRole.Link, new() { Name = "Give Panadol" }).ClickAsync();
        await Expect(page.Locator(".med .state")).ToContainTextAsync("May be given now");
        await Button(page, "Save").ClickAsync();
        // The live connection may tell of it before the save's own answer, which then puts Today back over whatever has been opened.
        if (script) await Expect(page.GetByText("Panadol recorded")).ToBeVisibleAsync();
        await Expect(page.Locator("#today .li .state")).ToContainTextAsync("Wait until");
        await OpenAsync(page, "Medicine");
        await Expect(page.Locator(".med .state")).ToContainTextAsync("Wait until");
        await Expect(page.Locator(".med .state svg")).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("dose", script, width));
    }

    /// <summary>Nothing was recorded, and on a small phone that's said further down than what's in sight when the form comes back: from the form's own page, or in the sheet over Today.
    /// It has the focus, and the box beside it has not: Save pressed twice is no yes.</summary>
    [Theory, InlineData(true, false, 390), InlineData(false, false, 390), InlineData(true, true, 390), InlineData(true, false, 1280), InlineData(true, true, 1280)]
    public async Task A_dose_that_wasnt_recorded_says_so_where_its_seen_and_only_a_yes_records_it(bool script, bool sheet, int width)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(1) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, false);
        var page = visit.Page;
        // As an iPhone SE is, less Safari's own bars.
        if (width == 390) await page.SetViewportSizeAsync(width, 550);
        var (reason, anyway) = (page.Locator("#sure-error"), page.GetByRole(AriaRole.Checkbox, new() { Name = "It was given. Record it anyway" }));

        async Task AskedAsync(Func<ILocator, Task> press)
        {
            await page.GotoAsync($"{app.Address}feeding/{(sheet ? "today" : "log/dose")}");
            if (sheet) await OpenAsync(page, "Medicine");
            await page.GetByRole(AriaRole.Radio, new() { Name = "Panadol" }).CheckAsync();
            await press(Button(page, "Save"));
            await Expect(reason).ToBeFocusedAsync();
        }

        // Not only within the window: the tabs are over the bottom of it.
        async Task SeenAsync(ILocator said)
        {
            for (var tries = 0; !await said.EvaluateAsync<bool>("el => { const r = el.getBoundingClientRect(), at = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); return !!at && el.contains(at); }"); tries++)
            {
                Assert.True(tries < 25, $"Out of sight: {said}");
                await page.WaitForTimeoutAsync(100);
            }
        }

        async Task<int> DosesAsync() => (await api.GetAsync<ListDosesResponse>($"doses?from={Rest.Ago(3).ToDateTime():yyyy-MM-ddTHH:mm:ssZ}")).Doses.Count;

        await AskedAsync(save => save.ClickAsync());
        foreach (var said in (ILocator[])[reason.GetByText("There's another dose at"), reason.GetByText("Nothing has been recorded."), anyway]) await SeenAsync(said);
        await visit.LooksRightAsync($"dose-refused-{width}{(sheet ? "-sheet" : script ? "" : "-plain")}");

        if (script)
        {
            // In text twice the size the reason is long, and its box is still in sight.
            await AskedAsync(async save => { await page.EvaluateAsync("() => { const large = new CSSStyleSheet(); large.replaceSync('p, label { font-size: 34px !important; line-height: 1.4 !important }'); document.adoptedStyleSheets = [large]; }"); await save.ClickAsync(); });
            await SeenAsync(anyway);
        }

        // Space, and Space again as soon as it can be.
        await AskedAsync(async save => { await save.FocusAsync(); await page.Keyboard.PressAsync(" "); });
        await page.Keyboard.PressAsync(" ");
        await Expect(anyway).Not.ToBeCheckedAsync();
        // Tapped twice, wherever the second lands.
        await AskedAsync(save => save.DblClickAsync());
        await Expect(anyway).Not.ToBeCheckedAsync();
        if (script)
        {
            // It lands on the box, the moment that's there.
            await page.EvaluateAsync("() => document.querySelector('[name=sure]').closest('label').remove()");
            await page.EvaluateAsync("() => { window.landed = 0; new MutationObserver(() => { const box = document.querySelector('[name=sure]'); if (box && !window.landed) { window.landed = 1; box.click(); box.closest('label').click(); } }).observe(document.body, { childList: true, subtree: true }); }");
            await page.GetByRole(AriaRole.Radio, new() { Name = "Panadol" }).CheckAsync();
            await Button(page, "Save").ClickAsync();
            await page.WaitForFunctionAsync("() => window.landed === 1");
            await Expect(reason).ToBeFocusedAsync();
            await Expect(anyway).Not.ToBeCheckedAsync();
            // Space held since before the box had the focus.
            await page.WaitForTimeoutAsync(1_000);
            await page.Keyboard.DownAsync(" ");
            await anyway.FocusAsync();
            await page.Keyboard.DownAsync(" ");
            await page.Keyboard.UpAsync(" ");
            await Expect(anyway).Not.ToBeCheckedAsync();
        }

        Assert.Equal(1, await DosesAsync());
        await YesAsync(anyway);
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#sure-error")).ToHaveCountAsync(0);
        await Expect(page.Locator("#today")).ToBeVisibleAsync();
        Assert.Equal(2, await DosesAsync());
    }
}

public class ElapsedTimeJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Fact]
    public async Task Elapsed_times_count_from_the_servers_clock()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
        // A phone whose clock is years out.
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var since = visit.Page.Locator("#today .nt time");
        await Expect(since).ToHaveTextAsync("1h");
        await visit.Page.Clock.FastForwardAsync("10:00");
        await Expect(since).ToHaveTextAsync("1h 10m");
    }
}

public class HomeJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task From_home_to_a_feed_and_back(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address.ToString());
        await Expect(page.Locator("main")).ToContainTextAsync("Vitamin D, not given yet");
        await page.GetByRole(AriaRole.Link, new() { Name = "Log a feed" }).First.ClickAsync();
        await page.GetByLabel("Vitamin D given").CheckAsync();
        await Button(page, "Save").ClickAsync();
        // From the form's own page, a boosted post and its redirect.
        await Expect(page.Locator("#today .head")).ToContainTextAsync("Breast");
        await page.GotoAsync(app.Address.ToString());
        await Expect(page.Locator("main .hero.small")).ToBeVisibleAsync();
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Vitamin D, not given yet");
        await visit.LooksRightAsync(Named("home", script, width));
    }
}
