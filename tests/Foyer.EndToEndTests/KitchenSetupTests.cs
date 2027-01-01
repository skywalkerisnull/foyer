using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>Mise's part of setting Foyer up: who eats, allergies, dinner, the shop and a few recipes. In both arrangements, as its answers are kept by Foyer.</summary>
public class KitchenSetupTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory, InlineData(false, true), InlineData(true, false)]
    public async Task Each_answer_is_saved_as_its_given_and_setup_says_whats_left(bool split, bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["mise"], () => [new Mise.Server.MiseModule()], null);
        using var api = await foyer.ApiAsync("parent");
        foreach (var (name, role) in new[] { ("Juno", 2), ("Kit", 2) }) (await api.PostAsJsonAsync("/v1/people", new { name, role, neverSignsIn = true }, Ct)).EnsureSuccessStatusCode();
        foreach (var step in new[] { "home.apps", "home.people", "home.place" }) (await api.PutAsJsonAsync("/v1/setup/steps/" + step, new { state = "SETUP_STATE_DONE" }, Ct)).EnsureSuccessStatusCode();
        async Task<Dictionary<string, string>> StepsAsync() => (await api.GetFromJsonAsync<JsonElement>("/v1/setup", Ct)).GetProperty("areas").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "mise").GetProperty("steps").EnumerateArray()
            .ToDictionary(s => s.GetProperty("id").GetString()!, s => s.TryGetProperty("state", out var state) ? state.GetString()! : "");

        var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script);
        await page.GotoAsync(foyer.Address + "setup");
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Meals · Mise") }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Meals", Level = 1 })).ToBeVisibleAsync();

        // Juno eats with them. Kit, a baby, doesn't yet.
        await page.GetByRole(AriaRole.Button, new() { Name = "Juno eats with us" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Juno eats with us" })).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "That’s everyone" }).ClickAsync();
        await Expect(page.GetByText("Saved.")).ToBeVisibleAsync();

        // One has an allergy, and the rest have none.
        var juno = page.Locator("details").Filter(new() { HasText = "Juno" });
        if (await juno.GetAttributeAsync("open") is null) await juno.Locator("summary").ClickAsync();
        await page.GetByLabel("What is Juno allergic to?").FillAsync("kiwi, cashews");
        await juno.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator(".row__sub", new() { HasText = "kiwi, cashews" })).ToBeVisibleAsync();
        Assert.Equal("", (await StepsAsync())["mise.allergies"].Replace("SETUP_STATE_UNSPECIFIED", "", StringComparison.Ordinal));
        while (await page.GetByRole(AriaRole.Button, new() { NameRegex = new(" has none$") }).CountAsync() is > 0 and var left)
        {
            await page.GetByRole(AriaRole.Button, new() { NameRegex = new(" has none$") }).First.ClickAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { NameRegex = new(" has none$") })).ToHaveCountAsync(left - 1);
        }

        await page.GetByLabel("Usual time").FillAsync("18:00");
        await page.Locator("#dinner").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.GetByText("Saved.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Radio, new() { NameRegex = new("^Somewhere else") }).CheckAsync();
        await Expect(page.GetByLabel("Your Coles store’s number")).ToBeHiddenAsync();
        await page.Locator("#shop").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("saved=mise.shop"));
        Assert.Equal(["mise.starters", "mise.meals"], (await StepsAsync()).Where(s => s.Value != "SETUP_STATE_DONE").Select(s => s.Key));
        var settings = (await api.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().ToDictionary(s => s.GetProperty("id").GetString()!, s => s.TryGetProperty("value", out var v) ? v.GetString() : "");
        Assert.Equal(("18:00", "false"), (settings["mise.eat_at"], settings["mise.coles"]));

        // Back to setup by way of the recipes.
        await page.Locator("#starters").GetByRole(AriaRole.Link, new() { Name = "Choose some" }).ClickAsync();
        await page.GetByRole(AriaRole.Checkbox).First.CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add to our recipes" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Meals", Level = 1 })).ToBeVisibleAsync();
        await Expect(page.Locator("#starters")).ToHaveCountAsync(0);
        // And by way of a ready-made meal.
        await page.Locator("#meals").GetByRole(AriaRole.Link, new() { Name = "Choose some" }).ClickAsync();
        await page.GetByRole(AriaRole.Checkbox).First.CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add to our meals" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Meals", Level = 1 })).ToBeVisibleAsync();
        await Expect(page.Locator("#meals")).ToHaveCountAsync(0);
        Assert.All((await StepsAsync()).Values, v => Assert.Equal("SETUP_STATE_DONE", v));
    }

    /// <summary>Nobody is given a store. A home that looks products up is asked for its own, in setup and where it would have looked. Without script, so nothing is ever searched for here.</summary>
    [Fact]
    public async Task Products_wait_for_the_home_to_choose_its_store()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["mise"], () => [new Mise.Server.MiseModule()], null, "--Coles:Enabled=true", "--Coles:SearchPartner=someone");
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/settings/mise.coles", new { value = "true" }, Ct)).EnsureSuccessStatusCode();
        foreach (var (width, scheme) in new[] { (320, ColorScheme.Light), (1440, ColorScheme.Dark), (390, ColorScheme.Light) })
        {
            var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script: false, scheme, width);
            await page.GotoAsync(foyer.Address + "mise/products/search?ingredient=flour&q=flour");
            await Expect(page.GetByText("Which Coles store is yours?")).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveCountAsync(0);
            await SetupJourneyTests.ShotAsync(page, $"find-no-store-{width}-{scheme}".ToLowerInvariant());
            if (width != 390)
            {
                await page.Context.CloseAsync();
                continue;
            }

            await page.GetByRole(AriaRole.Link, new() { Name = "Choose your store" }).ClickAsync();
            await Expect(page.GetByText("Coles store searched").First).ToBeVisibleAsync();

            await page.GotoAsync(foyer.Address + "setup/part/mise");
            await Expect(page.GetByText("Which Coles store is yours? Products can’t be looked up until you say")).ToBeVisibleAsync();
            await page.GotoAsync(foyer.Address + "mise/setup");
            var store = page.GetByLabel("Your Coles store’s number");
            await Expect(store).ToHaveValueAsync("");
            await store.FillAsync("7");
            await page.Locator("#shop").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Expect(page.GetByLabel("Your Coles store’s number")).ToHaveValueAsync("7");
            await page.GotoAsync(foyer.Address + "setup/part/mise");
            await Expect(page.GetByText("Which Coles store is yours?")).ToHaveCountAsync(0);
            await page.GotoAsync(foyer.Address + "mise/products/search?ingredient=flour");
            await Expect(page.GetByRole(AriaRole.Searchbox)).ToBeVisibleAsync();
        }
    }
}
