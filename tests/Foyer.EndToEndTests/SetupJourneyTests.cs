using System.Net.Http.Json;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>Setting Foyer up (ADR-0026) in a browser, from Home and back to it. With FOYER_SHOTS set to a folder, the pictures are put there.</summary>
public class SetupJourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Arrangement> StartAsync(Services services, string runBy = "") => Arrangement.StartAsync(services, split: false, ["mise", "feeding", "prospera", "potager", "tablinum"],
        () => [new Mise.Server.MiseModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, "--Foyer:RunBy=" + runBy);

    private Task<IPage> SignedInAsync(Arrangement foyer, bool script = true, ColorScheme scheme = ColorScheme.Light, int width = 390) => SignedInAsync(browser, foyer, script, scheme, width);

    internal static async Task<IPage> SignedInAsync(Browser browser, Arrangement foyer, bool script = true, ColorScheme scheme = ColorScheme.Light, int width = 390)
    {
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 844 }, TimezoneId = "Australia/Perth", Locale = "en-AU" });
        context.SetDefaultTimeout(15_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#me")).ToBeVisibleAsync();
        return page;
    }

    internal static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
        await page.EvaluateAsync("() => document.fonts.ready");
        // All of it: the page scrolls inside its frame, so a taller window is the way to see the rest.
        var (width, tall) = (page.ViewportSize!.Width, await page.EvaluateAsync<int>("() => [...document.querySelectorAll('*')].reduce((most, e) => Math.max(most, e.scrollHeight), 0)"));
        await page.SetViewportSizeAsync(width, Math.Max(844, tall + 140));
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png") });
        await page.SetViewportSizeAsync(width, 844);
    }

    /// <summary>Nothing runs off the side, and everything to press is big enough.</summary>
    internal static async Task FitsAsync(IPage page)
    {
        Assert.Equal(await page.EvaluateAsync<int>("() => document.documentElement.clientWidth"), await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
        Assert.Empty(await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('main :is(a, button, select, input[type=checkbox])')].filter(e => { const r = (e.closest('label') ?? e).getBoundingClientRect(); return r.width && r.height < 43.5; }).map(e => e.outerHTML.slice(0, 90))"));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_new_home_goes_from_home_through_the_basics(bool script)
    {
        await using var foyer = await StartAsync(services);
        var page = await SignedInAsync(foyer, script);
        await page.GetByRole(AriaRole.Link, new() { Name = "Start", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Set up Foyer", Level = 1 })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Start", Exact = true }).ClickAsync();

        var meals = page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("^Meals · Mise") });
        await Expect(meals).Not.ToBeCheckedAsync();
        await meals.CheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("^Garden · Potager") }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();

        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Who else uses it?" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Add someone" }).ClickAsync();
        await page.GetByLabel("Name").FillAsync("Kit");
        await page.GetByLabel("A child").CheckAsync();
        await page.GetByLabel("They won't be signing in, like a baby").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.GetByText("Child, only in the records")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "That’s everyone" }).ClickAsync();

        // This phone is the best guess, where there's script to say where it is.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Your home" })).ToBeVisibleAsync();
        if (script) await Expect(page.GetByLabel("What time is it there?")).ToHaveValueAsync("Australia/Perth");
        else await page.GetByLabel("What time is it there?").SelectOptionAsync("Australia/Perth");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();

        await Expect(page.GetByText(new System.Text.RegularExpressions.Regex("^3 of [5-9] done$"))).ToBeVisibleAsync();
        await Expect(page.GetByText("Alex and Kit")).ToBeVisibleAsync();
        await Expect(page.GetByText("Perth time").First).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "settings/apps");
        await Expect(page.Locator("#on-mise")).ToBeCheckedAsync();
        await Expect(page.Locator("#on-prospera")).Not.ToBeCheckedAsync();
        await page.GotoAsync(foyer.Address.ToString());
        // Then each app's own, and what's theirs.
        await page.GetByRole(AriaRole.Link, new() { Name = "Carry on" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Meals", Level = 1 })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Done", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^This phone") }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "This phone", Level = 1 })).ToBeVisibleAsync();
        await Expect(page.GetByText("Android:")).ToBeVisibleAsync();
        await Expect(page.GetByText("iPhone or iPad:").First).ToBeVisibleAsync(new() { Visible = !script });
        // This browser has them blocked, as a phone that was told no has: what to do comes first, and the button is for after.
        if (script)
        {
            await Expect(page.GetByText("Notifications are blocked for Foyer")).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "I’ve allowed them, try again" }).ClickAsync();
            await Expect(page.GetByText("Nothing will come to this phone until")).ToBeVisibleAsync();
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "I don’t want any" }).ClickAsync();
        await Expect(page.GetByText(new System.Text.RegularExpressions.Regex("^4 of [5-9] done$"))).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "setup/look");
        await page.GetByLabel("Dark", new() { Exact = true }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.GetByText("Next in setup: Meals")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Stop showing this" }).ClickAsync();
        await Expect(page.GetByText("Stop showing this")).ToHaveCountAsync(0);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Away_from_home_the_phones_time_is_a_press_of_its_own(bool script)
    {
        await using var foyer = await StartAsync(services);
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -28.0, longitude = 153.0, town = "Gullhaven" }, Ct)).EnsureSuccessStatusCode();
        // Without script the phone can't say, so it's one that said so before.
        var page = await SignedInAsync(foyer, script: true);
        await Expect(page.Locator("body")).ToContainTextAsync("Set up Foyer");
        for (var i = 0; i < 40 && !await page.EvaluateAsync<bool>("async () => (await (await fetch('/time-zone')).text()).includes('(Perth)')"); i++) await Task.Delay(150, Ct);
        if (!script) page = await SignedInAsync(foyer, script: false);

        await page.GotoAsync(foyer.Address + "setup/place");
        var zone = page.GetByLabel("What time is it there?");
        await Expect(zone).ToHaveValueAsync("Australia/Brisbane");
        await Expect(page.GetByText("This phone says Perth")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Use that instead" }).ClickAsync();
        await Expect(page.GetByText("Saved. Your home goes by Perth")).ToBeVisibleAsync();
        await Expect(zone).ToHaveValueAsync("Australia/Perth");
        await Expect(page.GetByText("This phone says")).ToHaveCountAsync(0);
    }

    /// <summary>A home from before there was setup, as the migration marks it: a line on Home, put away for good with one press.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_home_already_in_use_gets_one_line(bool script)
    {
        await using var foyer = await StartAsync(services);
        await using (var scope = foyer.Front.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            foreach (var id in new[] { "home.before", "home.apps", "home.people" }) db.SetupSteps.Add(new() { Id = id, State = 1, At = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        foreach (var (width, scheme) in new[] { (320, ColorScheme.Light), (1440, ColorScheme.Dark), (390, ColorScheme.Light) })
        {
            var page = await SignedInAsync(foyer, script, scheme: scheme, width: width);
            await page.GotoAsync(foyer.Address.ToString());
            await Expect(page.GetByRole(AriaRole.Link, new() { NameRegex = new("still to do in setup$") })).ToBeVisibleAsync();
            await Expect(page.GetByText("Stop showing this")).ToHaveCountAsync(0);
            // The apps' cards beside it have links of their own size.
            Assert.Equal(await page.EvaluateAsync<int>("() => document.documentElement.clientWidth"), await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
            foreach (var at in new[] { page.Locator(".setup .brief a"), page.Locator(".setup .brief button") }) Assert.InRange((await at.BoundingBoxAsync())!.Height, 43.5f, 60);
            await ShotAsync(page, $"home-in-use-{width}-{scheme}".ToLowerInvariant());
            if (width == 390)
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Don’t show this" }).ClickAsync();
                await Expect(page.GetByText("still to do in setup")).ToHaveCountAsync(0);
            }

            await page.Context.CloseAsync();
        }
    }

    [Fact]
    public async Task Every_page_of_it_fits_a_phone_and_a_wide_screen()
    {
        await using var foyer = await StartAsync(services, "alex");
        // Before the others are added, as whoever sets Foyer up is: signing in once Robin is here asks who they are.
        var first = await SignedInAsync(foyer);
        using var api = await foyer.ApiAsync("parent");
        foreach (var (name, role, never) in new[] { ("Robin", 1, false), ("Juno", 2, false), ("Kit", 2, true) }) (await api.PostAsJsonAsync("/v1/people", new { name, role, neverSignsIn = never }, Ct)).EnsureSuccessStatusCode();
        // What's left over leads to the services, on the page of whoever runs Foyer.
        await first.GotoAsync(foyer.Address + "setup");
        await first.GetByRole(AriaRole.Link, new() { NameRegex = new("^Extras") }).ClickAsync();
        await Expect(first).ToHaveURLAsync(foyer.Address + "running#services");
        await Expect(first.GetByRole(AriaRole.Link, new() { NameRegex = new("^Weather station") })).ToBeInViewportAsync();
        await first.Context.CloseAsync();
        foreach (var chosen in new[] { false, true })
        {
            if (chosen)
            {
                (await api.PutAsJsonAsync("/v1/setup/steps/home.apps", new { state = "SETUP_STATE_DONE" }, Ct)).EnsureSuccessStatusCode();
                (await api.PutAsJsonAsync("/v1/setup/steps/home.people", new { state = "SETUP_STATE_DONE" }, Ct)).EnsureSuccessStatusCode();
                (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -32.0, longitude = 116.0, town = "Gullhaven" }, Ct)).EnsureSuccessStatusCode();
            }

            foreach (var (width, scheme) in new[] { (320, ColorScheme.Light), (390, ColorScheme.Light), (390, ColorScheme.Dark), (1440, ColorScheme.Light), (1440, ColorScheme.Dark) })
            {
                var page = await SignedInAsync(foyer, scheme: scheme, width: width);
                foreach (var (path, name) in new[] { ("", "home"), ("setup", "setup"), ("setup/apps", "apps"), ("setup/people", "people"), ("setup/place", "place"), ("setup/phone", "phone"), ("setup/look", "look"), ("setup/backups", "backups"), ("mise/setup", "meals"), ("notifications", "notifications") })
                {
                    await page.GotoAsync(foyer.Address + path);
                    if (path.Contains("setup", StringComparison.Ordinal)) await FitsAsync(page);
                    await ShotAsync(page, $"{name}-{(chosen ? "part-way" : "new")}-{width}-{scheme}".ToLowerInvariant());
                }

                await page.Context.CloseAsync();
            }
        }
    }
}
