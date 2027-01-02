using Foyer.StandIns;
using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

[assembly: AssemblyFixture(typeof(Services))]
[assembly: AssemblyFixture(typeof(Foyer.EndToEndTests.Browser))]

namespace Foyer.EndToEndTests;

public sealed class Browser : IAsyncLifetime
{
    private readonly BrowserServer server = new();
    private IPlaywright playwright = null!;
    public IBrowser Chromium { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await server.StartAsync();
        playwright = await Playwright.CreateAsync();
        Chromium = await server.ConnectAsync(playwright.Chromium);
    }

    public async ValueTask DisposeAsync()
    {
        playwright?.Dispose();
        await server.DisposeAsync();
    }
}

/// <summary>It feels like one application, whichever way it's running.</summary>
public class ShellJourneyTests(Services services, Browser browser)
{
    public static TheoryData<bool> Both => [false, true];

    private async Task<IPage> SignInAsync(Arrangement foyer, string username, BrowserNewContextOptions? options = null)
    {
        var context = await browser.Chromium.NewContextAsync(options);
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(username);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return page;
    }

    /// <summary>A switch in Settings saves as it's pressed, once the page's script is there to hear it. On a slow phone it can be pressed before that.</summary>
    [Fact]
    public async Task A_switch_pressed_before_the_script_is_there_is_saved()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new() { ServiceWorkers = ServiceWorkerPolicy.Block });
        string[] ids = ["home.setup_shown", "home.assistants"];
        ILocator Of(string id) => page.Locator($"[id='{id}']");
        var held = new TaskCompletionSource();
        await page.RouteAsync("**/_foyer/js/foyer.js*", async route => { await held.Task; await route.ContinueAsync(); });
        await page.GotoAsync(foyer.Address + "settings/at/" + ids[0], new() { WaitUntil = WaitUntilState.Commit });
        foreach (var id in ids)
        {
            if (!await Of(id).IsVisibleAsync()) await page.Locator("details", new() { Has = Of(id) }).Last.Locator("summary").First.ClickAsync();
            await Expect(Of(id).GetByRole(AriaRole.Switch)).ToBeCheckedAsync();
            // Until then there's a button, as there is without JavaScript.
            await Expect(Of(id).GetByRole(AriaRole.Button, new() { Name = "Save" })).ToBeVisibleAsync();
            await Of(id).GetByRole(AriaRole.Switch).UncheckAsync();
        }

        // The second's answer comes once the page has come to rest from the first's, so that what's shown is the second's doing alone.
        var (first, second, posts) = (new TaskCompletionSource(), new TaskCompletionSource(), 0);
        await page.RouteAsync("**/settings/**", async route =>
        {
            if (route.Request.Method == "POST" && Interlocked.Increment(ref posts) == 2)
            {
                first.TrySetResult();
                await second.Task;
            }

            await route.ContinueAsync();
        });
        held.SetResult();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await Expect(Of(ids[0]).GetByRole(AriaRole.Switch, new() { IncludeHidden = true })).Not.ToBeCheckedAsync();
        await page.WaitForTimeoutAsync(500);
        second.SetResult();
        await Expect(Of(ids[^1]).GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved.");
        await Expect(Of(ids[^1]).GetByRole(AriaRole.Switch)).ToBeInViewportAsync();
        await Expect(page.Locator($"[id='{ids[^1]}'] :focus, [id='{ids[^1]}']:focus")).ToHaveCountAsync(1);
        await page.UnrouteAllAsync();
        foreach (var id in ids)
        {
            await page.GotoAsync(foyer.Address + "settings/at/" + id);
            await Expect(Of(id).GetByRole(AriaRole.Switch)).ToBeCheckedAsync(new() { Checked = false });
        }

        // And nothing is sent for one that nobody pressed: not for a page that's loaded again, or gone back to.
        var sent = 0;
        page.Request += (_, r) => { if (r.Method == "POST") Interlocked.Increment(ref sent); };
        await page.ReloadAsync();
        await page.GotoAsync(foyer.Address + "people");
        await page.GoBackAsync();
        await Expect(Of(ids[^1])).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(1000);
        Assert.Equal(0, sent);
    }

    /// <summary>One form of each part has the same test; what each lands on is found here, in the shell (js/foyer.js).</summary>
    [Fact]
    public async Task A_refused_form_goes_to_the_first_thing_wrong()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = Landing.Width, Height = Landing.Height }, HasTouch = true });
        await page.GotoAsync(new Uri(foyer.Address, "people/new").ToString());
        await page.Locator("#name").FillAsync("Sam");
        await page.Locator("#born").FillAsync("soon");
        await page.Locator("#main").GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.Locator("#born-error")).Not.ToBeEmptyAsync();
        await page.LandsOnAsync("#born");
        // Of two, the first.
        await page.Locator("#name").FillAsync("");
        await page.Locator("#main").GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.Locator("#name-error")).Not.ToBeEmptyAsync();
        await page.LandsOnAsync("#name");

        // An answer that the browser opened itself, and one about no field.
        await page.GotoAsync(new Uri(foyer.Address, "notifications?problem=That+didn%27t+work").ToString());
        await page.LandsOnAsync("#main .note.wrong");
        // Nothing wrong: the page, from the top.
        await page.GotoAsync(new Uri(foyer.Address, "people/new").ToString());
        await Expect(page.Locator("#main [tabindex='-1']:focus, #main input:focus")).ToHaveCountAsync(0);
    }

    /// <summary>The page has something wrong on it whatever was sent: Home Assistant can't be reached.</summary>
    [Fact]
    public async Task A_standing_warning_isnt_taken_for_a_refusal_and_one_folded_away_goes_to_the_first_thing_wrong()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        using (var api = await foyer.ApiAsync("parent"))
        {
            foreach (var (path, body) in new (string, object)[]
            {
                ("connections/home-assistant", new { address = "http://192.168.1.20:8123", token = Outside.HouseToken }),
                ("weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }),
            })
            {
                using var answer = await api.PutAsJsonAsync("/v1/" + path, body, TestContext.Current.CancellationToken);
                Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }
        }

        foyer.Outside.Answering = false;
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = Landing.Width, Height = Landing.Height }, HasTouch = true, ServiceWorkers = ServiceWorkerPolicy.Block });
        var (main, standing) = (page.Locator("#main"), page.Locator("#main .wrong[data-standing]"));
        await page.GotoAsync(new Uri(foyer.Address, "weather/place").ToString());
        await Expect(standing).Not.ToHaveCountAsync(0);

        // A search that finds something.
        await page.GetByLabel("Town", new() { Exact = true }).FillAsync("Dubbo");
        await main.GetByRole(AriaRole.Button, new() { Name = "Find", Exact = true }).ClickAsync();
        await Expect(main.GetByText("Which one?")).ToBeInViewportAsync();
        await Expect(standing).Not.ToHaveCountAsync(0);
        await Expect(main).ToBeFocusedAsync();
        // A good save.
        await main.Locator("input[name=town]").First.CheckAsync();
        await main.GetByRole(AriaRole.Button, new() { Name = "Use this town" }).ClickAsync();
        await Expect(main.Locator(".note[role=status]")).ToBeInViewportAsync();
        await Expect(standing).Not.ToHaveCountAsync(0);
        await Expect(main).ToBeFocusedAsync();

        // A real one, in a part of the page that comes back folded away.
        await page.RouteAsync("**/weather/place", async route =>
        {
            if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
            var got = await route.FetchAsync();
            await route.FulfillAsync(new() { Response = got, Body = (await got.TextAsync()).Replace("<details open", "<details", StringComparison.Ordinal) });
        });
        await main.GetByText("Not in the list").ClickAsync();
        await page.Locator("#name").FillAsync("Mallee Hollow");
        await page.Locator("#latitude").FillAsync("up a bit");
        await page.Locator("#longitude").FillAsync("150");
        await main.GetByRole(AriaRole.Button, new() { Name = "Use this place" }).ClickAsync();
        await page.LandsOnAsync("#main details[open] .wrong:not(:empty)");

        // And one that its address tells of, which the page opened by itself has too.
        await page.GotoAsync(new Uri(foyer.Address, "weather/place?error=That+didn%27t+work").ToString());
        await page.LandsOnAsync("#main .note.wrong");
    }

    private static ILocator Area(IPage page, string name) => page.Locator("#switcher nav a").Filter(new() { HasText = name });

    private static async Task SwitchAsync(IPage page, string name)
    {
        await page.Locator("#switcher summary").ClickAsync();
        await Area(page, name).ClickAsync();
    }

    [Fact]
    public async Task Choosing_a_town_on_a_phone()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "settings/shared");
        await page.GetByRole(AriaRole.Link, new() { Name = "Where home is" }).ClickAsync();
        await page.GetByLabel("Town", new() { Exact = true }).FillAsync("bris");
        await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();
        await page.GetByLabel("Brisbane, Queensland").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Use this town" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("What's sent to Open-Meteo: −27.5, 153.0 and 50 m. Nothing else.");
        await page.GetByLabel("Subtropical", new() { Exact = true }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Saved.");
        await Expect(page.GetByLabel("Subtropical", new() { Exact = true })).ToBeCheckedAsync();
        // Its worker looks every ten seconds.
        for (var i = 0; i < 40 && !foyer.Weather.Asked.Any(r => r.RequestUri!.AbsolutePath == "/v1/archive"); i++) await Task.Delay(500, TestContext.Current.CancellationToken);
        await page.GotoAsync(foyer.Address + "weather");
        await Expect(page.Locator("main")).ToContainTextAsync("Weather from just now");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Weather data by Open-Meteo.com" })).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
    }

    /// <summary>A row above on every screen, and a side in the margin of a wide one. A part with neither is as it was, and nothing moves on the way to it.</summary>
    [Theory, InlineData(390, false), InlineData(1100, false), InlineData(1440, true), InlineData(1920, true)]
    public async Task A_part_has_its_own_row_and_side(int width, bool sided)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = width, Height = 844 }, ColorScheme = width == 390 ? ColorScheme.Dark : ColorScheme.Light });
        async Task PictureAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
            // Until one page has faded into the next, a picture is of the one before.
            await page.WaitForFunctionAsync("() => !document.getAnimations().some(a => a.effect?.pseudoElement?.startsWith('::view-transition'))");
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"around-{name}-{width}.png") });
        }

        await page.GotoAsync(foyer.Address + "alpha/plan");
        await Expect(page.Locator(".above")).ToContainTextAsync("Dinner at six");
        await PictureAsync("with");
        var (above, main, wrap) = ((await page.Locator(".above").BoundingBoxAsync())!, (await page.Locator("#main").BoundingBoxAsync())!, (await page.Locator("#main .wrap").BoundingBoxAsync())!);
        Assert.True(above.Height <= 64 && above.Y + above.Height <= main.Y + 1, $"The row is {above.Height} high and ends at {above.Y + above.Height}; the page starts at {main.Y}.");
        Assert.True((await page.Locator(".above a").BoundingBoxAsync())!.Height >= 44);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth && document.getElementById('main').scrollWidth <= document.getElementById('main').clientWidth"), "Something runs off the side.");
        var side = page.Locator(".beside");
        if (sided)
        {
            var box = (await side.BoundingBoxAsync())!;
            Assert.True(box.X + box.Width <= wrap.X, $"The side ends at {box.X + box.Width}, over the page that starts at {wrap.X}.");
            await side.GetByRole(AriaRole.Link, new() { Name = "Coming soon" }).ClickAsync();
            await page.WaitForURLAsync("**/alpha/soon");
            await Expect(side.Locator("[aria-current=page]")).ToHaveTextAsync("Coming soon");
        }
        else
        {
            await Expect(side).ToBeHiddenAsync();
        }

        await SwitchAsync(page, "Beta");
        await page.WaitForURLAsync("**/beta/week");
        await Expect(page.Locator(".above, .beside")).ToHaveCountAsync(0);
        await PictureAsync("without");
        var other = (await page.Locator("#main .wrap").BoundingBoxAsync())!;
        Assert.True(Math.Abs(other.X - wrap.X) < 1 && Math.Abs(other.Width - wrap.Width) < 1, $"The page is at {other.X}, {other.Width} wide, and was at {wrap.X}, {wrap.Width} wide.");
    }

    /// <summary>
    /// The icon's shortcuts are everyone's, so one can be pressed signed out, or by someone its part is closed to. The first signs in and
    /// goes on to that page. The second gets what any page that isn't there gives, with a way Home.
    /// </summary>
    [Fact]
    public async Task A_shortcut_leads_somewhere_whoever_presses_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var context = await browser.Chromium.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address + "alpha/plan");
        await page.Locator("input[name=username]").FillAsync("child-sam");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await page.WaitForURLAsync(foyer.Address + "alpha/plan");

        using var parent = await foyer.ApiAsync("parent");
        (await parent.PutAsJsonAsync("/v1/parts/alpha", new { adultsOnly = true }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await page.GotoAsync(foyer.Address + "alpha/plan");
        await Expect(page.Locator("h1")).ToHaveTextAsync("There's nothing here");
        await page.GetByRole(AriaRole.Link, new() { Name = "Go to Home" }).ClickAsync();
        await page.WaitForURLAsync(foyer.Address.ToString());

        var nobody = await (await browser.Chromium.NewContextAsync()).NewPageAsync();
        await nobody.GotoAsync(foyer.Address + "alpha/plan");
        await nobody.Locator("input[name=username]").FillAsync("norole-kim");
        await nobody.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(nobody.Locator("h1")).ToHaveTextAsync("That isn't open to you");
    }

    /// <summary>An iPhone never offers to install anything, so the menu says how. Nowhere else does.</summary>
    [Fact]
    public async Task On_an_iPhone_the_menu_says_how_to_put_it_on_the_home_screen()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new()
        {
            UserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1",
            ViewportSize = new() { Width = 390, Height = 844 },
        });
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByText("Put Foyer on your Home Screen").ClickAsync();
        await Expect(page.GetByText("Tap Add to Home Screen, then Add.")).ToBeVisibleAsync();
        await Expect(page.Locator("#me")).ToHaveAttributeAsync("open", "");

        var computer = await SignInAsync(foyer, "alex");
        await computer.Locator("#me > summary").ClickAsync();
        await Expect(computer.Locator("#install-iphone")).ToBeHiddenAsync();
    }

    /// <summary>A phone somewhere new says so by itself, once; choosing a zone holds wherever the phone is.</summary>
    [Fact]
    public async Task Foyer_goes_by_where_the_device_is_until_told_otherwise()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new() { TimezoneId = "Australia/Perth", ViewportSize = new() { Width = 390, Height = 844 } });
        await Expect(page.Locator("#said")).ToContainTextAsync("Your times are now Perth's");
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.Locator("main")).ToContainTextAsync("Times are Perth's, 2 hours behind home.");
        await Expect(page.Locator("#app")).ToHaveAttributeAsync("data-zone", "Australia/Perth");
        await page.GetByRole(AriaRole.Link, new() { Name = "Your time zone" }).Last.ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("in Perth. That's 2 hours behind home");
        await page.GetByLabel("Go by").SelectOptionAsync("Australia/Brisbane");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("in Brisbane.");
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("behind home");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Moving_between_areas_never_loads_a_page(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var page = await SignInAsync(foyer, "alex");
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        await page.EvaluateAsync("window.same = true");

        await SwitchAsync(page, "Alpha");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/alpha/plan$"));
        await Expect(page.Locator("#switcher summary")).ToContainTextAsync("Alpha");
        await Expect(page).ToHaveTitleAsync("Plan");
        await page.Locator("nav.tabs a", new() { HasText = "Notes" }).ClickAsync();
        await Expect(page.Locator("nav.tabs [aria-current=page]")).ToHaveTextAsync("Notes");

        // A link goes straight across, and Back comes back.
        await page.Locator("nav.tabs a", new() { HasText = "Plan" }).ClickAsync();
        await page.Locator("a.link", new() { HasText = "About $38 to make" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Costs");
        await Expect(page.Locator("#switcher summary")).ToContainTextAsync("Beta");
        await Expect(page.Locator("nav.tabs [aria-current=page]")).ToHaveTextAsync("Costs");
        Assert.True(await page.EvaluateAsync<bool>("window.same === true"));
        await page.GoBackAsync();
        await Expect(page.Locator("#switcher summary")).ToContainTextAsync("Alpha");

        // Each area opens where it was left.
        await page.Locator("nav.tabs a", new() { HasText = "Notes" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Notes");
        await SwitchAsync(page, "Beta");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Costs");
        await SwitchAsync(page, "Alpha");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Notes");

        // A form saves in place.
        await page.GetByLabel("Note").FillAsync("Buy a pumpkin");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await Expect(page.Locator(".alpha-note")).ToContainTextAsync("Buy a pumpkin");
        Assert.Empty(problems);
    }

    /// <summary>A page may say which address the switcher comes back to, but only one of its own part's.</summary>
    [Fact]
    public async Task An_area_comes_back_to_the_address_its_page_asks_for()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        var own = foyer.Address.GetLeftPart(UriPartial.Authority);
        foreach (var (asked, remembered) in new[]
        {
            ("/alpha/plan?week=now", "/alpha/plan?week=now"), (own + "/alpha/plan#top", "/alpha/plan"),
            // Anything else is as if it hadn't asked.
            (null, null), ("", null), ("https://elsewhere.example/alpha/plan", null), ("//elsewhere.example/alpha/plan", null), ("/\\elsewhere.example/alpha/plan", null), ("javascript:alert(1)", null), ("https://", null),
            ("/beta/costs", null), ("/alpha/../beta/costs", null), ("/alpha/%2e%2e/beta/costs", null), ("/alphabet", null), ("/", null),
        })
        {
            var at = "/alpha/notes" + (asked is null ? "" : "?remember=" + Uri.EscapeDataString(asked));
            await page.GotoAsync(own + at);
            await Expect(page.Locator("h1")).ToHaveTextAsync("Notes");
            await Expect(Area(page, "Alpha")).ToHaveAttributeAsync("href", remembered ?? at);
        }

        // From another area.
        await page.GotoAsync(own + "/alpha/notes?remember=" + Uri.EscapeDataString("/alpha/plan"));
        await SwitchAsync(page, "Beta");
        await Expect(page.Locator("#switcher summary")).ToContainTextAsync("Beta");
        await SwitchAsync(page, "Alpha");
        await Expect(page).ToHaveURLAsync(own + "/alpha/plan");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Turning_a_part_off_in_settings_takes_it_away_everywhere(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var page = await SignInAsync(foyer, "alex");
        await Expect(page.Locator("a[href='/attention'] b")).ToContainTextAsync("1");
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Settings" }).ClickAsync();
        await page.Locator(".subtabs").GetByRole(AriaRole.Link, new() { Name = "Apps" }).ClickAsync();
        await page.GetByRole(AriaRole.Switch, new() { Name = "Beta on" }).ClickAsync();
        await Expect(page.Locator("#switcher nav a", new() { HasText = "Beta" })).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Switch, new() { Name = "Beta on" })).Not.ToBeCheckedAsync();
        await Arrangement.SettleAsync();
        await SwitchAsync(page, "Alpha");
        await Expect(page.Locator("h2").First).ToHaveTextAsync("Roast chicken");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("$38");
        await page.GotoAsync(foyer.Address + "beta/costs");
        await Expect(page.Locator("h1")).ToHaveTextAsync("There's nothing here");
    }

    /// <summary>ADR-0010: the week, what the parts have on it, and how much of their own someone shares.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task The_calendar_shows_the_week_and_shares_by_choice(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        foyer.Outside.Graph.Add(("calendarView", $$$"""{"value":[{"subject":"Doctor","sensitivity":"normal","showAs":"busy","start":{"dateTime":"{{{DateTime.UtcNow.AddDays(1):yyyy-MM-dd}}}T02:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"{{{DateTime.UtcNow.AddDays(1):yyyy-MM-dd}}}T03:00:00.0000000","timeZone":"UTC"}}]}"""));
        foyer.Outside.Graph.Add(("me/calendars?", """{"value":[{"id":"main","name":"Calendar","isDefaultCalendar":true}]}"""));
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = script });
        await page.GetByRole(AriaRole.Link, new() { Name = "Calendar", Exact = true }).ClickAsync();
        await Expect(page.Locator("main table")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "List", Exact = true }).ClickAsync();
        await Expect(page.Locator("main table")).ToHaveCountAsync(0);
        await Expect(page.GetByText("Roast chicken")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Your calendars" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Your calendars", Level = 1 })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Connections" })).ToBeVisibleAsync();

        // Connected by the API: the way there and back through Microsoft has tests of its own.
        await using (var scope = foyer.Front.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Host.Data.HomeDbContext>();
            var alex = db.People.Single().Id;
            await scope.ServiceProvider.GetRequiredService<Host.Connections.ConnectionStore>().SaveAsync("microsoft-365", alex, "alex@example.com", null, "refresh", TestContext.Current.CancellationToken);
            scope.ServiceProvider.GetRequiredService<Host.Connections.AccessTokens>().Keep(db.Connections.Single().Id, new string('t', 40), DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow);
        }

        // The device keeps the view: this is the list.
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.GetByText("Busy", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText("Doctor")).ToHaveCountAsync(0);
        await page.GotoAsync(foyer.Address + "calendar/calendars");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Calendar" }).SelectOptionAsync("Everything");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save Calendar" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Calendar" })).ToHaveValueAsync("3");
        await Expect(page.GetByText("Saved.")).ToBeInViewportAsync();
        // What's on the lit tab can be read: it isn't written in its own colour.
        Assert.True(await page.Locator(".tab[aria-current]").EvaluateAsync<bool>("e => getComputedStyle(e).color !== getComputedStyle(e).backgroundColor"));
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"calendar-{(script ? "a" : "b")}.png"), FullPage = true });
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.GetByText("Doctor")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Next", Exact = true }).ClickAsync();
        await Expect(page.GetByText("Doctor")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Today", Exact = true }).Last.ClickAsync();
        await Expect(page.GetByText("Doctor")).ToBeVisibleAsync();
    }

    /// <summary>ADR-0010: a school's calendar, by the address it gives.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_calendar_is_added_by_its_address_and_removed(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        foyer.Outside.Calendars["/school.ics"] = (System.Net.HttpStatusCode.OK,
            $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:Hill School\r\nBEGIN:VEVENT\r\nUID:1\r\nDTSTART;VALUE=DATE:{DateTime.UtcNow.AddDays(2):yyyyMMdd}\r\nSUMMARY:Sports day\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "calendar/calendars");
        await page.GetByLabel("Its address").FillAsync("https://calendars.example/none.ics");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();
        await Expect(page.GetByText("There's no calendar at that address.")).ToBeInViewportAsync();
        Assert.DoesNotContain("none.ics", page.Url);

        await page.GetByLabel("Its address").FillAsync("webcal://calendars.example/school.ics");
        // Only that somebody's busy, unless whoever adds it says the family may see more.
        await Expect(page.Locator("#web-sharing option:checked")).ToHaveTextAsync("Only when I'm busy");
        await page.Locator("#web-sharing").SelectOptionAsync("Everything");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();
        await Expect(page.GetByText("Added.")).ToBeInViewportAsync();
        await page.GotoAsync(foyer.Address + "calendar?view=list");
        await Expect(page.GetByText("Sports day")).ToBeVisibleAsync();
        await Expect(page.GetByText("All day · Hill School")).ToBeVisibleAsync();
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"web-calendar-{(script ? "a" : "b")}.png"), FullPage = true });

        await page.GotoAsync(foyer.Address + "calendar/calendars");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove Hill School" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "What the family sees" })).ToBeVisibleAsync();
        await Expect(page.GetByText("Hill School")).ToHaveCountAsync(0);
    }

    /// <summary>ADR-0008: with a script it's saved as it's changed; without, with a button, and an unticked switch is off.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_setting_is_changed_and_says_by_whom(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = script });
        async Task SaveAsync(string id)
        {
            if (!script) await page.Locator($"[id='{id}'] .save").ClickAsync();
        }

        await page.GotoAsync(foyer.Address + "settings/apps/alpha");
        var specials = page.GetByRole(AriaRole.Switch, new() { Name = "Specials" });
        // The button is only for a browser that needs it.
        await Expect(page.Locator(".part .save:visible")).ToHaveCountAsync(await page.Locator(script ? ".part:not(.now)" : ".part").CountAsync());
        await specials.ClickAsync();
        await SaveAsync("alpha.specials");
        await Expect(page.Locator("[id='alpha.specials']")).ToContainTextAsync("Changed by alex on");
        await Expect(specials).ToBeCheckedAsync();
        await specials.ClickAsync();
        await SaveAsync("alpha.specials");
        await Expect(page.Locator("[id='alpha.specials']")).Not.ToContainTextAsync("Changed by");
        await Expect(specials).Not.ToBeCheckedAsync();
        if (script)
        {
            await Expect(specials).ToBeFocusedAsync();
            // A list by keyboard changes at each key: nothing is saved until it's said.
            await page.GotoAsync(foyer.Address + "settings/at/home.time_zone");
            await page.GetByLabel("Time zone", new() { Exact = true }).FocusAsync();
            await page.Keyboard.PressAsync("ArrowDown");
            await page.Keyboard.PressAsync("ArrowDown");
            await Expect(page.GetByLabel("Time zone", new() { Exact = true })).ToBeFocusedAsync();
            await Expect(page.GetByLabel("Time zone", new() { Exact = true })).Not.ToHaveValueAsync("Australia/Brisbane");
            await page.ReloadAsync();
            await Expect(page.GetByLabel("Time zone", new() { Exact = true })).ToHaveValueAsync("Australia/Brisbane");
            await page.GotoAsync(foyer.Address + "settings/apps/alpha");
        }

        await page.GetByLabel("Cooking", new() { Exact = true }).SelectOptionAsync("curry");
        await page.Locator("[id='alpha.style'] .save").ClickAsync();
        await Expect(page.Locator("[id='alpha.style']")).ToContainTextAsync("Changed by alex on");
        await Expect(page.GetByLabel("Cooking", new() { Exact = true })).ToHaveValueAsync("curry");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Everything_works_without_javascript(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = false });
        await SwitchAsync(page, "Alpha");
        await page.Locator("nav.tabs a", new() { HasText = "Notes" }).ClickAsync();
        await page.GetByLabel("Note").FillAsync("Without a script");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await Expect(page.Locator(".alpha-note")).ToContainTextAsync("Without a script");
        await page.Locator("a[aria-label=Search]").ClickAsync();
        await page.GetByRole(AriaRole.Searchbox).FillAsync("chicken");
        await page.GetByRole(AriaRole.Button, new() { Name = "Search" }).ClickAsync();
        await page.Locator("a.li", new() { HasText = "Roast chicken" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("This week's dinners");
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "People" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Add someone" }).ClickAsync();
        await page.GetByLabel("Name").FillAsync("Robin");
        await page.GetByLabel("A child").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Robin");
        await page.GotoAsync(foyer.Address + "settings/apps");
        await page.GetByRole(AriaRole.Switch, new() { Name = "Alpha on" }).UncheckAsync();
        await page.Locator("#part-alpha").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#switcher nav a", new() { HasText = "Alpha" })).ToHaveCountAsync(0);
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("input[name=username]")).ToBeVisibleAsync();
    }

    /// <summary>Someone added before they first signed in says who they are, once, and an adult says it's so. The same without JavaScript.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Someone_new_says_who_they_are_and_goes_on_to_the_page_they_wanted(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await SignInAsync(foyer, "alex");
        await alex.GotoAsync(foyer.Address + "people/new");
        await alex.GetByLabel("Name").FillAsync("Gran");
        await alex.GetByLabel("An adult").CheckAsync();
        await alex.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(alex.Locator("main")).ToContainTextAsync("Gran");

        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address + "alpha/notes");
        await page.Locator("input[name=username]").FillAsync("margaret");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Who are you?");
        await Expect(page.Locator("#switcher")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "I'm Gran" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(foyer.Address + "alpha/notes");
        await Expect(page.Locator("#me > summary")).ToHaveAttributeAsync("aria-label", "Gran: your menu");

        await alex.GotoAsync(foyer.Address + "attention");
        await Expect(alex.Locator("main")).ToContainTextAsync("Is this Gran?");
        await alex.GetByRole(AriaRole.Button, new() { Name = "Yes, that's Gran" }).ClickAsync();
        await Expect(alex.Locator("main")).Not.ToContainTextAsync("Is this Gran?");
    }

    [Fact] // Split only: whole, a part can't stop by itself.
    public async Task A_part_that_stops_leaves_the_rest_usable()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        var page = await SignInAsync(foyer, "alex");
        await SwitchAsync(page, "Alpha");
        await foyer.StopOneAsync("beta");
        await page.Locator("nav.tabs a", new() { HasText = "Plan" }).ClickAsync();
        await Expect(page.Locator(".gone")).ToHaveTextAsync("Beta isn't available just now");
        await SwitchAsync(page, "Beta");
        await Expect(page.Locator("h1")).ToHaveTextAsync("This part isn't available just now");
        await SwitchAsync(page, "Alpha");
        await Expect(page.Locator("h2")).ToHaveTextAsync("Roast chicken");
    }

    [Fact]
    public async Task Search_finds_things_without_putting_the_words_in_an_address()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Request += (_, r) => asked.Enqueue(r.Url);
        await page.Locator("a.ib[aria-label=Search]").ClickAsync();
        await page.Locator("input[name=q]").FillAsync("chicken");
        await page.Locator("form.find button").ClickAsync();
        await Expect(page.Locator("main a.li strong")).ToHaveTextAsync("Roast chicken");
        await Expect(page.Locator("input[name=q]")).ToHaveValueAsync("chicken");
        Assert.DoesNotContain(asked, a => a.Contains("chicken", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_theme_chosen_is_kept_and_auto_follows_the_device(bool javaScript)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = javaScript, ColorScheme = ColorScheme.Light });
        Task<string> Ground() => page.Locator("body").EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor");
        async Task ChooseAsync(string name)
        {
            await page.Locator("#me > summary").ClickAsync();
            await page.Locator(".themes button", new() { HasText = name }).ClickAsync();
        }

        await ChooseAsync("Dark");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        await page.GotoAsync(foyer.Address + "alpha/plan");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        Assert.Equal("rgb(15, 18, 17)", await Ground());

        await ChooseAsync("Auto");
        await Expect(page.Locator("html")).Not.ToHaveAttributeAsync("data-theme", "dark");
        Assert.Equal("rgb(243, 245, 244)", await Ground());
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        Assert.Equal("rgb(15, 18, 17)", await Ground());
    }

    [Fact]
    public async Task Nothing_scrolls_sideways_and_every_control_can_be_pressed()
    {
        // Three companies' models, one of them gone from the gateway, so that Settings has everything it can have to say.
        await using var foyer = await Arrangement.StartAsync(services, split: false, ["alpha", "beta", "gamma"], () => [new Alpha(), new Beta(), new Gamma()], null,
        [
            .. Arrangement.WithLumen, "--Lumen:Models:0:Alias=far", "--Lumen:Models:0:Title=The far one that thinks for longer", "--Lumen:Models:0:SentTo=Elsewhere Incorporated, in the United States of America",
            "--Lumen:Models:1:Alias=old", "--Lumen:Models:1:Title=The old one", "--Lumen:Models:1:SentTo=Gone Ltd",
        ]);
        foyer.Gateway.Aliases = ["mock", "far"];
        await SignInAsync(foyer, "alex");
        await using (var data = Npgsql.NpgsqlDataSource.Create(foyer.Database))
        await using (var asks = data.CreateCommand("""
            INSERT INTO home.assistant_asks SELECT gen_random_uuid(), id, 'helper', 'alpha', true, NULL, NULL, NULL, 1, now(), now() + interval '1 hour' FROM home.people WHERE subject = 'alex';
            INSERT INTO home.assistant_asks SELECT gen_random_uuid(), id, 'helper', 'alpha', true, 'shout', NULL, NULL, 1, now(), now() + interval '1 hour' FROM home.people WHERE subject = 'alex';
            INSERT INTO home.settings (id, value) VALUES ('home.agreed:alpha:514DB9BF96B7', E'Nobody Pty Ltd\nalpha.chat'), ('home.agreed:gamma:670B7558CC6B', E'Gone Ltd\ngamma.chat'),
                ('home.model:alpha.tidy', 'far'), ('home.model:gamma.chat', 'old');
            INSERT INTO home.lumen_conversations SELECT '00000000-0000-0000-0000-000000000001', id, 'alpha', 'What did everyone say about dinner on Sunday, and has anyone answered?', now() FROM home.people WHERE subject = 'alex';
            INSERT INTO home.lumen_messages (id, conversation_id, question, text, looked_at, kept, cut_short, at) VALUES (9001, '00000000-0000-0000-0000-000000000001', true, 'What did everyone say about dinner on Sunday?', '{}', '{@to:AAAAAAAAAAAA,alpha}', false, now()),
                (9002, '00000000-0000-0000-0000-000000000001', false, E'## Sunday\n\nSam wants **roast chicken**. See [the plan](/alpha/plan).\n\n- One\n- Two\n\n| Day | Dinner | Who is cooking it | What else goes with it | Notes |\n|---|---|---|---|---|\n| Sunday | Roast chicken with everything | Sam and Alex | Potatoes, peas and gravy | Averyveryverylongwordwithoutanybreaksinitatall |', '{Read the notes}', '{alpha}', true, now());
            INSERT INTO home.lumen_drafts (id, message_id, place, part, tool, arguments, says, state, problem, runs_out_at) SELECT gen_random_uuid(), 9002, s, 'alpha', 'add_note', '{}', E'Text: “Roast at six, please”\nWho: “Everyone”', s, NULL, now() + interval '1 day' FROM generate_series(1, 5) s;
            INSERT INTO home.assistant_grants SELECT id, 'helper', 'beta', false, now() + interval '3 days', now() FROM home.people WHERE subject = 'alex';
            INSERT INTO home.assistant_acts (person_id, assistant, part, tool, looked, outcome, at) SELECT id, 'helper', 'beta', 'add_note', false, 1, now() FROM home.people WHERE subject = 'alex'
            """)) await asks.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        // Every container reads what was chosen again within two seconds.
        await Task.Delay(3000, TestContext.Current.CancellationToken);
        var wrong = new List<string>();
        var shots = Environment.GetEnvironmentVariable("FOYER_SHOTS");
        await Task.WhenAll(new[] { (360, 740, ColorScheme.Light), (390, 844, ColorScheme.Dark), (799, 900, ColorScheme.Light), (1280, 860, ColorScheme.Light), (1280, 860, ColorScheme.Dark) }.Select(async size =>
        {
            var (width, height, scheme) = size;
            var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = width, Height = height }, ColorScheme = scheme });
            foreach (var path in new[] { "", "alpha/plan", "alpha/notes", "beta/week", "attention", "search", "people", "people/new", "assistants", "settings", "settings/shared", "settings/apps", "settings/apps/alpha", "settings?show=changed", "settings/changes", "connections", "calendar", "calendar?view=week", "calendar?view=list", "calendar/calendars", "time-zone", "about", "about/licences", "weather", "weather/place", "lumen", "lumen/00000000-0000-0000-0000-000000000001", "nothing" })
            {
                await page.GotoAsync(foyer.Address + path);
                await page.EvaluateAsync("document.fonts.ready");
                foreach (var menu in new[] { null, "#switcher", "#me" })
                {
                    if (menu is not null) await page.Locator(menu + " > summary").ClickAsync();
                    // Only what can be pressed, and not links inside a sentence or a heading's row.
                    var found = await page.EvaluateAsync<string[]>("""
                        () => { const out = []; const m = document.querySelector('main');
                          for (const e of [document.documentElement, m]) if (e.scrollWidth > e.clientWidth) out.push('scrolls sideways');
                          for (const e of document.querySelectorAll('.settings-page .part')) if (e.offsetHeight > 400) out.push(`${e.getAttribute('id')} is ${e.offsetHeight} high`);
                          for (const e of document.querySelectorAll('.ib,.sw,.tab,.btn,.row,.box,summary,select,.themes button,.dots label')) { if (!e.checkVisibility({ contentVisibilityAuto: true })) continue; const r = e.getBoundingClientRect();
                            if (r.width && (r.height < 38 || r.width < 38)) out.push(`${e.className || e.tagName} is ${Math.round(r.width)}x${Math.round(r.height)}`);
                            if (r.width && (r.left < 0 || r.right > innerWidth + 1)) out.push(`${e.className} is off the side`); }
                          return out; }
                        """);
                    lock (wrong) wrong.AddRange(found.Select(f => $"{width} {scheme} /{path} {menu}: {f}"));
                    // Those with more to say than fits are seen whole.
                    var tall = shots is not null && menu is null && (path is "settings" or "about" || path.StartsWith("lumen", StringComparison.Ordinal));
                    if (tall) await page.SetViewportSizeAsync(width, 3000);
                    if (shots is not null && (menu is null || path == "")) await page.ScreenshotAsync(new() { Path = $"{shots}/{width}{scheme}-{path.Replace("?view=", "-").Replace("?show=", "-").Split('?')[0].Replace('/', '_')}{menu?.TrimStart('#')}.png" });
                    if (tall) await page.SetViewportSizeAsync(width, height);
                }
            }
        }));
        Assert.Empty(wrong.Distinct());
    }

    /// <summary>What a phone kept of a part outlives the part's container being replaced, and a phone that never had its rules gets them later.</summary>
    [Fact]
    public async Task A_part_being_replaced_doesnt_empty_what_a_phone_kept_of_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        var page = await SignInAsync(foyer, "alex");
        var other = await SignInAsync(foyer, "sam");
        const string Kept = "async () => !!(await (await caches.open('foyer-pages-v1')).match('/alpha/plan'))";
        const string Save = "async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }";
        // Asked for afresh, as opening Foyer again would; true when there's a new worker.
        const string Update = """
            async () => {
              const r = await navigator.serviceWorker.ready, before = r.active;
              await r.update().catch(() => {});
              for (const until = Date.now() + 5000; (r.installing || r.waiting) && Date.now() < until;) await new Promise(d => setTimeout(d, 50));
              return r.active !== before;
            }
            """;
        await page.EvaluateAsync(Save);
        await page.UntilAsync(Kept);

        await foyer.StopOneAsync("alpha");
        Assert.False(await page.EvaluateAsync<bool>(Update));
        await page.EvaluateAsync(Save);
        await page.WaitForTimeoutAsync(1000);
        Assert.True(await page.EvaluateAsync<bool>(Kept));

        // One that starts without Alpha has no rules of its, and fetches them once it's back.
        await other.EvaluateAsync("async () => { await (await navigator.serviceWorker.ready).unregister(); for (const name of await caches.keys()) await caches.delete(name); }");
        await other.ReloadAsync();
        await other.EvaluateAsync(Save);
        await other.WaitForTimeoutAsync(500);
        Assert.False(await other.EvaluateAsync<bool>(Kept));
        await foyer.StartOneAsync("alpha");
        // Until the front has heard from Alpha the worker is as it was, so it's asked for again, as the next opening would.
        var renewed = false;
        for (var until = DateTime.UtcNow.AddSeconds(15); !renewed && DateTime.UtcNow < until;)
        {
            renewed = await other.EvaluateAsync<bool>(Update);
            if (!renewed) await Task.Delay(300, TestContext.Current.CancellationToken);
        }

        Assert.True(renewed);
        await other.EvaluateAsync(Save);
        await other.UntilAsync(Kept);

        // Closed to one of them, it goes from their phone and stays on the other's.
        using var api = await foyer.ApiAsync("parent");
        var people = System.Text.Json.JsonDocument.Parse(await api.GetStringAsync("/v1/people", TestContext.Current.CancellationToken)).RootElement.GetProperty("people").EnumerateArray();
        var sam = people.First(p => p.GetProperty("name").GetString() == "sam").GetProperty("id").GetString();
        (await api.PatchAsync($"/v1/people/{sam}/access", new StringContent("""{"changes":{"alpha":false}}""", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await other.EvaluateAsync(Save);
        await other.UntilAsync("async () => !(await (await caches.open('foyer-pages-v1')).match('/alpha/plan'))");
        await page.EvaluateAsync(Save);
        await page.WaitForTimeoutAsync(1000);
        Assert.True(await page.EvaluateAsync<bool>(Kept));
    }

    /// <summary>A change still waiting isn't thrown away by signing out without a word.</summary>
    [Fact]
    public async Task Signing_out_with_something_unsent_asks_first()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        // As one that's stuck: made by somebody else, so it isn't sent.
        await page.EvaluateAsync("() => localStorage.setItem('foyer.outbox', JSON.stringify([{ id: crypto.randomUUID(), url: '/alpha/notes/add', fields: [['text', 'x']], label: 'Note', user: 'robin' }]))");
        // It says why it's still there, and what can be done.
        await page.EvaluateAsync("() => foyer.refresh()");
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("made with another sign-in");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Remove those" })).ToBeVisibleAsync();
        var said = new List<string>();
        var agree = false;
        page.Dialog += async (_, d) => { said.Add(d.Message); await (agree ? d.AcceptAsync() : d.DismissAsync()); };
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        Assert.Contains("hasn't been sent yet", Assert.Single(said));
        Assert.Contains("Note", await page.EvaluateAsync<string>("() => localStorage.getItem('foyer.outbox')"));
        await Expect(page.Locator("#me")).ToBeVisibleAsync();
        agree = true;
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(page.Locator("input[name=username]")).ToBeVisibleAsync();
    }

    /// <summary>A page that opened just as the first worker took over isn't that worker's. A reload past the worker gives the same page every time. It keeps the pages all the same.</summary>
    [Fact]
    public async Task A_page_the_worker_missed_still_has_the_pages_kept()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        var page = await SignInAsync(foyer, "alex");
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller?.state === 'activated'");
        await page.EvaluateAsync("async () => { await caches.delete('foyer-pages-v1'); }");
        var browser = await page.Context.NewCDPSessionAsync(page);
        await page.EvaluateAsync("() => { window.before = true; }");
        await browser.SendAsync("Page.reload", new() { ["ignoreCache"] = true });
        await page.WaitForFunctionAsync("() => !window.before && document.readyState === 'complete'");
        Assert.True(await page.EvaluateAsync<bool>("() => navigator.serviceWorker.controller === null"));

        await page.UntilAsync("async () => !!(await (await caches.open('foyer-pages-v1')).match('/'))");
    }

    /// <summary>A part can say that it keeps nothing on a device. Home shows it as ever, and the Home that is kept leaves it out, one kept before that too.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task The_home_a_phone_keeps_leaves_out_a_part_that_keeps_nothing(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var page = await SignInAsync(foyer, "alex");
        const string Kept = "async () => (await (await (await caches.open('foyer-pages-v1')).match('/'))?.text()) ?? ''";
        async Task<string> KeptAsync()
        {
            for (var i = 0; i < 100; i++)
            {
                if (await page.EvaluateAsync<string>(Kept) is { Length: > 0 } kept) return kept;
                await page.WaitForTimeoutAsync(100);
            }

            throw new TimeoutException("No Home was kept.");
        }

        const string Drop = "async () => { await (await caches.open('foyer-pages-v1')).delete('/'); }";
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");

        // As it's looked at, and as the worker saves by itself.
        foreach (var save in (Func<Task>[])[() => page.ReloadAsync(), () => page.EvaluateAsync("async () => { (await navigator.serviceWorker.ready).active.postMessage('save'); }")])
        {
            await page.EvaluateAsync(Drop);
            await save();
            var kept = await KeptAsync();
            Assert.Contains("Roast chicken", kept, StringComparison.Ordinal);
            Assert.DoesNotContain("safe to spend", kept, StringComparison.Ordinal);
            await Expect(page.Locator("#main")).ToContainTextAsync("safe to spend");
        }

        // One from a worker of before goes as the next takes over.
        await page.EvaluateAsync("""
            async () => {
              await (await caches.open('foyer-pages-v1')).put('/', new Response('<html >safe to spend', { headers: { 'Content-Type': 'text/html', 'X-Saved': new Date().toISOString(), 'X-Stamp': '' } }));
              await (await navigator.serviceWorker.ready).unregister();
            }
            """);
        await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller?.state === 'activated'");
        Assert.DoesNotContain("safe to spend", await page.EvaluateAsync<string>(Kept), StringComparison.Ordinal);

        await page.ReloadAsync();
        await KeptAsync();
        await page.Context.SetOfflineAsync(true);
        await page.ReloadAsync();
        await Expect(page.Locator("#main")).ToContainTextAsync("Roast chicken");
        await Expect(page.Locator("#main")).Not.ToContainTextAsync("safe to spend");
    }

    /// <summary>Saved a moment ago, then something waiting is sent: the kept pages are fetched again, now rather than in five minutes.</summary>
    [Fact]
    public async Task What_was_sent_later_is_on_the_kept_pages()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; sessionStorage.setItem('foyer.saved', Date.now() + 1000000); localStorage.setItem('foyer.outbox', JSON.stringify([{ id: crypto.randomUUID(), url: '/alpha/notes/add', fields: [['text', 'x']], label: 'Note', user: document.querySelector('meta[name=foyer-user]').content }])); window.dispatchEvent(new Event('online')); }");
        await page.WaitForFunctionAsync("() => localStorage.getItem('foyer.outbox') === '[]'");
        await page.WaitForFunctionAsync("() => Number(sessionStorage.getItem('foyer.saved') ?? 0) < Date.now() + 500000");
    }

    /// <summary>A kept page gives way to the real one when the signal is back, but not over what somebody has tapped. An iPhone doesn't focus what is tapped.</summary>
    [Fact]
    public async Task What_was_tapped_and_not_sent_keeps_the_page()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        await page.GotoAsync(new Uri(foyer.Address, "/alpha/notes").ToString());
        await page.EvaluateAsync("""
            () => {
              document.querySelector('main form').insertAdjacentHTML('afterbegin', '<label><input type="radio" name="kind" value="wet">Wet</label><label><input type="radio" name="kind" value="dirty">Dirty</label><input type="time" name="at" value="10:00" aria-label="At">');
              document.querySelector('main').insertAdjacentHTML('beforeend', '<form id="tick" action="/alpha/notes/add"><label><input type="checkbox" name="on">Tick</label></form>');
              document.querySelector('#tick input').addEventListener('change', e => { e.target.form.addEventListener('submit', s => s.preventDefault()); e.target.form.requestSubmit(); });
            }
            """);
        Task<bool> BusyAsync() => page.EvaluateAsync<bool>("() => { document.activeElement?.blur(); return foyer.busy(); }");
        Assert.False(await BusyAsync());
        await page.GetByText("Tick").ClickAsync();
        Assert.False(await BusyAsync());   // sent itself
        await page.GetByText("Wet").ClickAsync();
        Assert.True(await BusyAsync());
        await page.EvaluateAsync("() => document.querySelector('main form').reset()");
        Assert.False(await BusyAsync());
        // A page that sets the time itself isn't somebody setting it.
        await page.EvaluateAsync("() => { document.querySelector('[name=at]').value = '11:00'; }");
        Assert.False(await BusyAsync());
        await page.GetByLabel("At").FillAsync("00:20");
        Assert.True(await BusyAsync());
        await page.EvaluateAsync("() => document.querySelector('main form').reset()");
        Assert.False(await BusyAsync());
    }

    /// <summary>However many were refused, each is said.</summary>
    [Fact]
    public async Task Every_change_that_was_refused_later_is_said()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        await page.EvaluateAsync("() => { localStorage.setItem('foyer.outbox', JSON.stringify([...Array(12).keys()].map(n => ({ id: crypto.randomUUID(), url: '/alpha/notes/add', fields: [['text', 'refuse']], label: `Note ${n}`, user: document.querySelector('meta[name=foyer-user]').content })))); window.dispatchEvent(new Event('online')); }");
        await Expect(page.Locator("#sync-bar [role=alert]")).ToHaveCountAsync(12);
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Note 0");
    }
}
