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

    private async Task<IPage> SignInAsync(Arrangement foyer, bool script)
    {
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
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

        await page.GotoAsync(foyer.Address + "settings");
        await Expect(Switch(page, "Stars")).Not.ToBeCheckedAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Save rota", Exact = true })).ToBeVisibleAsync(new() { Visible = !script });
        await SetAsync("Rota for Robin", "Save rota for Robin", on: false);
        await Expect(page.Locator("#chores\\.rota-1")).ToContainTextAsync("Off. Changed by alex on");
        await Expect(Switch(page, "Rota for Juno")).ToBeCheckedAsync();
        await Expect(Switch(page, "Rota")).ToBeCheckedAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
        await page.GotoAsync(foyer.Address + "chores/jobs");
        await Expect(page.Locator("nav.tabs")).ToContainTextAsync("Rota");

        await page.GotoAsync(foyer.Address + "settings");
        await SetAsync("Rota", "Save rota", on: false);
        await Expect(Switch(page, "Rota for Juno")).ToHaveCountAsync(0);
        await Expect(page.Locator("main")).ToContainTextAsync("What was chosen for each child is kept");
        await page.GotoAsync(foyer.Address + "chores/jobs");
        await Expect(page.Locator("nav.tabs")).Not.ToContainTextAsync("Rota");
        await page.GotoAsync(foyer.Address + "chores/rota");
        await Expect(page.Locator("main")).Not.ToContainTextAsync("Whose turn");

        await page.GotoAsync(foyer.Address + "settings");
        await SetAsync("Rota", "Save rota", on: true);
        await Expect(Switch(page, "Rota for Robin")).Not.ToBeCheckedAsync();
        await Expect(Switch(page, "Rota for Juno")).ToBeCheckedAsync();
    }

    /// <summary>Logged with no connection, and the feature turned off before it was sent: it waits, saying why, and those after it go. Turned on again, it goes too.</summary>
    [Fact]
    public async Task Something_logged_offline_for_a_feature_since_turned_off_is_kept_with_why()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, script: true);
        await page.GotoAsync(foyer.Address + "settings");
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
        await Expect(bar.Locator("li")).ToHaveTextAsync("Robin: bath Rota is turned off in Foyer's settings. Kept here until it can be sent. Undo");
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
}
