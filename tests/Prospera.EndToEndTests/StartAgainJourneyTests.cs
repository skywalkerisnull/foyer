using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Clearing all of Prospera in a browser, and putting it back.</summary>
public sealed class StartAgainJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Everything_is_cleared_and_put_back_before_anyone_has_chosen_a_name(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript, phone: javaScript);
        // What the scripts fetched ahead mustn't show again afterwards.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync(scene.Everyday.Name);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/profile");
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Start again" }).ClickAsync();

        await page.GetByLabel("Type \"clear everything\" to confirm").FillAsync("clear");
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear everything in Prospera" }).ClickAsync();
        await Assertions.Expect(page.Locator("main").GetByRole(AriaRole.Alert)).ToContainTextAsync("Type the words clear everything to go on.");
        if (javaScript) await CheckAsync(page, "asked");
        await page.GetByLabel("Type \"clear everything\" to confirm").FillAsync("clear everything");
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear everything in Prospera" }).ClickAsync();
        await Assertions.Expect(page.Locator("[aria-labelledby=kept]")).ToContainTextAsync("cleared everything in Prospera");
        if (javaScript) await CheckAsync(page, "cleared");

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Which of these is you?");
        await Assertions.Expect(page.Locator("main")).Not.ToContainTextAsync(scene.Everyday.Name);
        if (javaScript) await CheckAsync(page, "choose");
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "See it" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Put back what was here before") }).ClickAsync();
        await Assertions.Expect(page.Locator("[aria-labelledby=past]")).ToContainTextAsync("was put back");

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync(scene.Everyday.Name);
    }

    // Axe is a script itself.
    private static async Task CheckAsync(IPage page, string when)
    {
        var found = await page.RunAxe();
        Assert.True(found.Violations.Length == 0, $"{when}: {string.Join("; ", found.Violations.Select(v => $"{v.Id} {string.Join(", ", v.Nodes.Select(n => n.Html))}"))}");
    }
}
