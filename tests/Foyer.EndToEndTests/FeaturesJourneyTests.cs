using System.Net.Http.Json;
using Foyer.Chores;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>ADR-0012, as an adult meets it on the settings page, with JavaScript or without.</summary>
public class FeaturesJourneyTests(Services services, Browser browser)
{
    private Task<Arrangement> StartAsync() => Arrangement.StartAsync(services, split: false, ["alpha", "chores"], () => [new Alpha(), new ChoresPart()], null);

    private async Task<IPage> SignInAsync(Arrangement foyer, bool script, string who = "alex", int width = 390, ColorScheme scheme = ColorScheme.Light)
    {
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(who);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#me")).ToBeVisibleAsync();
        return page;
    }

    private static ILocator Switch(IPage page, string name) => page.GetByRole(AriaRole.Switch, new() { Name = name, Exact = true });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_feature_is_turned_off_for_one_child_and_then_for_everyone(bool script)
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, script);
        async Task SetAsync(string name, string save, bool on)
        {
            await Switch(page, name).ClickAsync();
            if (!script) await page.GetByRole(AriaRole.Button, new() { Name = save, Exact = true }).ClickAsync();
            await Expect(Switch(page, name)).ToBeCheckedAsync(new() { Checked = on });
        }

        await page.GotoAsync(foyer.Address + "settings/apps/chores");
        await Expect(Switch(page, "Stars")).Not.ToBeCheckedAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Save rota", Exact = true })).ToBeVisibleAsync(new() { Visible = !script });
        await SetAsync("Rota for Robin", "Save rota for Robin", on: false);
        await Expect(page.Locator("#chores\\.rota-1")).ToContainTextAsync("Off. Changed by alex on");
        await Expect(Switch(page, "Rota for Juno")).ToBeCheckedAsync();
        await Expect(Switch(page, "Rota")).ToBeCheckedAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
        await page.GotoAsync(foyer.Address + "chores/jobs");
        await Expect(page.Locator("nav.tabs")).ToContainTextAsync("Rota");

        await page.GotoAsync(foyer.Address + "settings/apps/chores");
        await SetAsync("Rota", "Save rota", on: false);
        await Expect(Switch(page, "Rota for Juno")).ToHaveCountAsync(0);
        await Expect(page.Locator("main")).ToContainTextAsync("What was chosen for each child is kept");
        await page.GotoAsync(foyer.Address + "chores/jobs");
        await Expect(page.Locator("nav.tabs")).Not.ToContainTextAsync("Rota");
        await page.GotoAsync(foyer.Address + "chores/rota");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Whose turn");

        await page.GotoAsync(foyer.Address + "settings/apps/chores");
        await SetAsync("Rota", "Save rota", on: true);
        await Expect(Switch(page, "Rota for Robin")).Not.ToBeCheckedAsync();
        await Expect(Switch(page, "Rota for Juno")).ToBeCheckedAsync();
    }

    /// <summary>A setting found, changed where it lives, and put back. Going back is to what was found.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_setting_is_found_changed_and_put_back(bool script)
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, script);
        await page.GotoAsync(foyer.Address + "settings");
        await page.GetByLabel("Find a setting").FillAsync("seats");
        await page.GetByRole(AriaRole.Button, new() { Name = "Find", Exact = true }).ClickAsync();
        await Expect(page.Locator("main form.setting")).ToHaveCountAsync(0);
        var found = page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Seats.*Alpha") });
        var seats = page.Locator("[id='alpha.seats']");
        await found.ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/settings/apps/alpha\\?at=alpha\\.seats"));
        await Expect(seats).ToBeInViewportAsync();
        if (script) await Expect(seats).ToBeFocusedAsync();
        await page.GoBackAsync();
        await Expect(page.GetByLabel("Find a setting")).ToHaveValueAsync("seats");
        await found.ClickAsync();
        await page.GetByLabel("Seats", new() { Exact = true }).FillAsync("6");
        await page.Keyboard.PressAsync("Enter");
        await Expect(seats).ToContainTextAsync("Changed by alex on");
        await Expect(seats.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved.");
        if (script) await Expect(page.Locator("[id='alpha.seats-save']")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Changed (1)" }).ClickAsync();
        // The page before it has the same row, so it's this list that has to be there.
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Changed (1)" })).ToHaveAttributeAsync("aria-current", "true");
        await found.ClickAsync();
        await Expect(page.GetByLabel("Seats", new() { Exact = true })).ToHaveValueAsync("6");
        await page.GetByRole(AriaRole.Button, new() { Name = "Put back to 4: seats" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Changed (0)" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Nothing has been changed");
        await page.GetByRole(AriaRole.Link, new() { Name = "Past changes" }).ClickAsync();
        await Expect(page.Locator("ol.changes li").First).ToContainTextAsync("From 6 to usual, by alex");
        await Expect(page.Locator("ol.changes li")).ToHaveCountAsync(2);
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
    }

    /// <summary>A setting that asks first, and one that's away with its feature. With FOYER_SHOTS set to a folder, both are put there to look at.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_says_first_what_it_does_and_a_setting_goes_with_its_feature(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, ["alpha", "chores"], () => [new Alpha(), ChoresPart.Asking((c, _) => Task.FromResult<WhatChanges?>(
            c.Value == "8" ? new("Nobody has a day off.", "/chores/rota", "Change the rota") : null))], null);
        var page = await SignInAsync(foyer, script);
        async Task PicturesAsync(string name)
        {
            if (!script || Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
            foreach (var (width, scheme) in new[] { (1280, ColorScheme.Dark), (1280, ColorScheme.Light), (390, ColorScheme.Dark), (390, ColorScheme.Light) })
            {
                await page.SetViewportSizeAsync(width, 844);
                await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                await page.EvaluateAsync("document.fonts.ready");
                await page.ScreenshotAsync(new() { Path = $"{folder}/asks-{name}-{width}{scheme}.png" });
            }
        }

        await page.GotoAsync(foyer.Address + "settings/apps/chores");
        var most = page.Locator("[id='chores.most-value']");
        await most.FillAsync("8");
        await page.Locator("[id='chores.most-save']").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("Most jobs");
        await Expect(page.Locator("main")).ToContainTextAsync("Nobody has a day off. Change the rota");
        await PicturesAsync("first");
        await page.GetByRole(AriaRole.Link, new() { Name = "Leave it as it is" }).ClickAsync();
        await Expect(most).ToHaveValueAsync("3");
        await most.FillAsync("8");
        await page.Locator("[id='chores.most-save']").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Change it", Exact = true }).ClickAsync();
        await Expect(most).ToHaveValueAsync("8");

        await Switch(page, "Rota").ClickAsync();
        if (!script) await page.GetByRole(AriaRole.Button, new() { Name = "Save rota", Exact = true }).ClickAsync();
        await Expect(most).ToHaveCountAsync(0);
        var why = page.Locator("p.n", new() { HasText = "One more setting isn't here because Rota is off." });
        await why.ScrollIntoViewIfNeededAsync();
        await PicturesAsync("away");
        await why.GetByRole(AriaRole.Link, new() { Name = "Rota" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/settings/apps/chores\\?at=chores\\.rota"));
        await Switch(page, "Rota").ClickAsync();
        if (!script) await page.GetByRole(AriaRole.Button, new() { Name = "Save rota", Exact = true }).ClickAsync();
        await Expect(most).ToHaveValueAsync("8");
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
    }

    /// <summary>With FOYER_SHOTS set to a folder, the Settings page is put there to look at: an adult's and a child's, some of it changed, by phone and computer, light and dark.</summary>
    [Fact]
    public async Task What_the_settings_page_looks_like()
    {
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
        await using var foyer = await StartAsync();
        // By alex, so it says who.
        var alex = await SignInAsync(foyer, script: true);
        foreach (var (id, value) in new[] { ("alpha.seats", "6"), ("alpha.style", "curry"), ("home.week_starts", "Saturday") })
        {
            await alex.GotoAsync(foyer.Address + "settings/at/" + id);
            var control = alex.Locator($"[id='{id}-value']");
            if (id == "alpha.seats") await control.FillAsync(value);
            else await control.SelectOptionAsync(value);
            await alex.Locator($"[id='{id}-save']").ClickAsync();
            await Expect(alex.Locator($"[id='{id}']")).ToContainTextAsync("Changed by alex on");
        }

        var chose = await SignInAsync(foyer, script: true, "child-robin");
        await chose.GotoAsync(foyer.Address + "settings/at/home.week_starts");
        await chose.GetByLabel("Weeks start on, for you", new() { Exact = true }).SelectOptionAsync("Sunday");
        await chose.GetByRole(AriaRole.Button, new() { Name = "Save weeks start on, for you" }).ClickAsync();
        await Expect(chose.Locator("main")).ToContainTextAsync("You: Sunday.");
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            foreach (var (who, paths) in new[] { ("alex", new[] { "settings", "settings/shared", "settings/apps", "settings/apps/alpha", "settings/apps/chores", "settings?show=changed", "settings?q=seats", "settings/changes" }), ("child-robin", ["settings"]) })
            {
                var page = await SignInAsync(foyer, script: true, who, width, scheme);
                foreach (var path in paths)
                {
                    await page.GotoAsync(foyer.Address + path);
                    await page.EvaluateAsync("document.fonts.ready");
                    // The page scrolls inside Foyer, so it's given all the height it needs.
                    await page.SetViewportSizeAsync(width, await page.EvaluateAsync<int>("() => { const m = document.querySelector('main'); return m.scrollHeight + innerHeight - m.clientHeight; }"));
                    await page.ScreenshotAsync(new() { Path = $"{folder}/look-{who}-{width}{scheme}-{path.Replace('?', '-').Replace('/', '-').Replace('=', '-')}.png" });
                    await page.SetViewportSizeAsync(width, 844);
                }

                await page.Context.CloseAsync();
            }
        }
    }

    /// <summary>Logged with no connection, and the feature turned off before it was sent: it waits, saying why, and those after it go. Turned on again, it goes too.</summary>
    [Fact]
    public async Task Something_logged_offline_for_a_feature_since_turned_off_is_kept_with_why()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, script: true);
        await page.GotoAsync(foyer.Address + "settings/apps/chores");
        await Switch(page, "Rota").ClickAsync();
        await Expect(Switch(page, "Rota")).Not.ToBeCheckedAsync();
        await page.EvaluateAsync("""
            () => {
              const user = document.querySelector('meta[name=foyer-user]').content;
              localStorage.setItem('foyer.outbox', JSON.stringify([['/chores/rota/add', 'Robin: bath'], ['/alpha/notes/add', 'Eggs']].map(([url, text]) => ({ id: crypto.randomUUID(), url, fields: [['text', text]], label: text, user, undo: true }))));
            }
            """);
        await page.ReloadAsync();
        var bar = page.Locator("#sync-bar");
        await Expect(bar).ToContainTextAsync("1 change to send");
        await Expect(bar.Locator("li")).ToHaveTextAsync("Robin: bath Rota is turned off in Foyer's settings. Kept here until it can be sent. Remove");
        await Expect(bar.Locator("li")).ToBeVisibleAsync();
        // It isn't asked again and again, nor the page loaded over and over for it.
        await page.EvaluateAsync("() => { window.same = true; window.dispatchEvent(new Event('online')); }");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.True(await page.EvaluateAsync<bool>("() => window.same === true"));
        await Expect(bar.Locator("li")).ToHaveCountAsync(1);

        await Switch(page, "Rota").ClickAsync();
        await Expect(Switch(page, "Rota")).ToBeCheckedAsync();
        await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => localStorage.getItem('foyer.outbox') === '[]'");
        await Expect(bar).ToBeHiddenAsync();
        using var parent = await foyer.ApiAsync("parent");
        Assert.Contains("Robin: bath", await parent.GetStringAsync("/chores/v1/turns", TestContext.Current.CancellationToken));
        Assert.Contains("Eggs", await parent.GetStringAsync("/alpha/v1/notes", TestContext.Current.CancellationToken));
    }

    /// <summary>Kept for a feature that may never be on again, it can be let go of, though it was one with no Undo. Asked first, as it's lost.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Something_kept_with_why_can_be_removed_once_theyre_sure(bool undo)
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, script: true);
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        await page.GotoAsync(foyer.Address + "settings/apps/chores");
        await Switch(page, "Rota").ClickAsync();
        await Expect(Switch(page, "Rota")).Not.ToBeCheckedAsync();
        await page.EvaluateAsync("""
            undo => {
              const user = document.querySelector('meta[name=foyer-user]').content;
              localStorage.setItem('foyer.outbox', JSON.stringify([{ id: crypto.randomUUID(), url: '/chores/rota/add', fields: [['text', 'Robin: bath']], label: 'Robin: bath', user, undo }]));
            }
            """, undo);
        await page.ReloadAsync();
        var remove = page.Locator("#sync-bar").GetByRole(AriaRole.Button, new() { Name = "Remove Robin: bath", Exact = true });
        await Expect(remove).ToBeVisibleAsync();
        await Expect(page.Locator("#sync-bar li button")).ToHaveCountAsync(1);
        var box = await remove.BoundingBoxAsync();
        Assert.True(box is { Width: >= 44, Height: >= 44 }, $"{box?.Width} by {box?.Height}");

        var (asked, yes) = ("", false);
        page.Dialog += async (_, dialog) =>
        {
            asked = dialog.Message;
            await (yes ? dialog.AcceptAsync() : dialog.DismissAsync());
        };
        await remove.ClickAsync();
        Assert.Contains("lost", asked);
        Assert.Contains("Robin: bath", asked);
        await Expect(remove).ToBeVisibleAsync();
        Assert.Contains("Robin: bath", await page.EvaluateAsync<string>("() => localStorage.getItem('foyer.outbox')"));

        yes = true;
        await remove.ClickAsync();
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync();
        Assert.Equal("[]", await page.EvaluateAsync<string>("() => localStorage.getItem('foyer.outbox')"));
        Assert.Empty(errors);
    }
}
