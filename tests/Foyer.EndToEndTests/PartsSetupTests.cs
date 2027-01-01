using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>What the garden, the house, the baby and the money ask while Foyer is set up: each on the part's own pages, and done when something's really there. With FOYER_SHOTS set to a folder, the pictures are put there.</summary>
public class PartsSetupTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Arrangement> StartAsync(Services services, bool split, params string[] extra) => Arrangement.StartAsync(services, split, ["feeding", "prospera", "potager", "tablinum"],
        () => [new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, extra);

    private static async Task BasicsAsync(HttpClient api)
    {
        foreach (var step in new[] { "home.apps", "home.people", "home.place" }) (await api.PutAsJsonAsync("/v1/setup/steps/" + step, new { state = "SETUP_STATE_DONE" }, Ct)).EnsureSuccessStatusCode();
    }

    [Theory, InlineData(false, true), InlineData(true, false)]
    public async Task Each_app_says_whats_left_until_something_is_there(bool split, bool script)
    {
        await using var foyer = await StartAsync(services, split, "--Home:FirstIn=alex");
        using var api = await foyer.ApiAsync("parent");
        await BasicsAsync(api);
        var page = await SetupJourneyTests.SignedInAsync(browser, foyer, script);
        ILocator Row(string name) => page.GetByRole(AriaRole.Link, new() { NameRegex = new("^" + name) });
        ILocator Asked(string title) => page.Locator("main section").Filter(new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = title, Exact = true }) });

        // Nobody is in Prospera. It doesn't open by itself: one who may go first lets themselves in.
        await page.GotoAsync(foyer.Address + "setup");
        await Expect(Row("Money · Prospera")).ToContainTextAsync("Nobody can open it yet. You can let yourself in");
        await Row("Money · Prospera").ClickAsync();
        await page.Locator("#access fieldset").Filter(new() { HasText = "Prospera" }).GetByRole(AriaRole.Switch).First.CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save what they can do" }).ClickAsync();
        await Expect(page.GetByText("Saved.")).ToBeVisibleAsync();
        await Arrangement.SettleAsync();
        // Asked for the first time, an app in a container of its own may take longer than Foyer waits, and setup says so.
        for (var tries = 0; tries < 10; tries++)
        {
            await page.GotoAsync(foyer.Address + "setup");
            if (await page.GetByText("Prospera isn’t available just now").CountAsync() == 0) break;
        }

        await Expect(Row("Money · Prospera")).ToContainTextAsync("Say which one is you");
        await Row("Money · Prospera").ClickAsync();
        await page.GetByLabel("I'm new").CheckAsync(new() { Force = true });
        await page.GetByRole(AriaRole.Button, new() { Name = "Continue" }).ClickAsync();
        await Expect(page.GetByText("Add your first account")).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "setup");
        await Expect(Row("Money · Prospera")).ToContainTextAsync("2 to go");
        await Row("Money · Prospera").ClickAsync();
        await Expect(Asked("Your accounts")).ToContainTextAsync("To do");
        await Asked("Your accounts").GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page.GetByText("Add your first account")).ToBeVisibleAsync();

        // A bed, and the garden has what it needs. A map is only if they like.
        await page.GotoAsync(foyer.Address + "setup/part/potager");
        await Asked("Your first bed").GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/potager/beds/new"));
        using (var bed = await api.PostAsJsonAsync("/potager/v1/beds", new { name = "Long box", lengthCm = 180, widthCm = 90 }, Ct)) Assert.True(bed.IsSuccessStatusCode, await bed.Content.ReadAsStringAsync(Ct));
        await page.GotoAsync(foyer.Address + "setup/part/potager");
        await Expect(Asked("Your first bed")).ToContainTextAsync("Done");
        await Asked("Draw the garden").GetByRole(AriaRole.Button, new() { Name = "Not for us" }).ClickAsync();
        await Expect(Asked("Draw the garden")).ToContainTextAsync("Not for you");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/setup/part/potager"));

        await page.GotoAsync(foyer.Address + "setup/part/tablinum");
        await Asked("The first thing in the house").GetByRole(AriaRole.Link).ClickAsync();
        await page.Locator("[name='Form.Name']").FillAsync("Fridge");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Fridge", Level = 1 })).ToBeVisibleAsync();
        await page.GotoAsync(foyer.Address + "setup/part/tablinum");
        await Asked("Which bins go out, and when").GetByRole(AriaRole.Button, new() { Name = "Not for us" }).ClickAsync();
        await Expect(Asked("Which bins go out, and when")).ToContainTextAsync("Not for you");

        // Foods, as many as they leave ticked, and never a medicine.
        await page.GotoAsync(foyer.Address + "setup/part/feeding");
        await Expect(Asked("Name and date of birth")).ToContainTextAsync("To do");
        await Asked("First foods to start with").GetByRole(AriaRole.Link).ClickAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Fig", Exact = true }).UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add those ticked" }).ClickAsync();
        await Expect(page.GetByText("66 foods added")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "All of setup" }).ClickAsync();
        await Expect(Row("House · Tablinum")).ToContainTextAsync("Done");
        await Expect(Row("Garden · Potager")).ToContainTextAsync("Done");
        await Expect(Row("Baby · Feeding")).ToContainTextAsync("Name and date of birth");
        Assert.DoesNotContain("name", (await api.GetFromJsonAsync<JsonElement>("/feeding/v1/medicines", Ct)).ToString(), StringComparison.Ordinal);
    }

    /// <summary>Every page at every width, for its pictures, and that it fits.</summary>
    [Fact]
    public async Task Its_pages_fit_a_phone_and_a_computer()
    {
        await using var foyer = await StartAsync(services, split: false, "--Home:FirstIn=test-parent");
        using var api = await foyer.ApiAsync("parent");
        await BasicsAsync(api);
        // Someone who's in opens it to the other adult, whose pictures these are. Both have said who they are.
        var me = (await api.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString();
        (await api.PatchAsJsonAsync($"/v1/people/{me}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true } }, Ct)).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync("/v1/parts/prospera", new { letInOnly = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var first = await SetupJourneyTests.SignedInAsync(browser, foyer);
        await first.GotoAsync(foyer.Address + "prospera/accounts");
        await first.GetByLabel("I'm new").CheckAsync(new() { Force = true });
        await first.GetByRole(AriaRole.Button, new() { Name = "Continue" }).ClickAsync();
        await Expect(first.GetByText("Add your first account")).ToBeVisibleAsync();
        await first.Context.CloseAsync();
        foreach (var (width, scheme) in new[] { (320, ColorScheme.Light), (390, ColorScheme.Light), (390, ColorScheme.Dark), (1440, ColorScheme.Light), (1440, ColorScheme.Dark) })
        {
            var page = await SetupJourneyTests.SignedInAsync(browser, foyer, scheme: scheme, width: width);
            foreach (var (path, name) in new[] { ("setup", "all"), ("setup/part/potager", "garden"), ("setup/part/tablinum", "house"), ("setup/part/feeding", "baby"), ("setup/part/prospera", "money"), ("feeding/foods/first?setup=true", "foods") })
            {
                await page.GotoAsync(foyer.Address + path);
                await SetupJourneyTests.FitsAsync(page);
                await SetupJourneyTests.ShotAsync(page, $"{name}-parts-{width}-{scheme}".ToLowerInvariant());
            }

            await page.Context.CloseAsync();
        }
    }
}
