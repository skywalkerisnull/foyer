using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Letting an assistant read, seeing what it looked at, and stopping it.</summary>
public sealed class AssistantJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Someone_allows_an_assistant_sees_what_it_looked_at_and_stops_it(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript, phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/profile");
        await Expect(page.Locator("#main")).ToContainTextAsync("You haven't let an assistant in.");
        await page.OpenPanelAsync("AI assistant", javaScript);
        var panel = page.Locator("#panel");
        await Expect(panel).ToContainTextAsync("An assistant you connect can't read anything.");
        await Expect(panel).ToContainTextAsync("It goes to the company behind the assistant, and can't be taken back.");

        await panel.GetByRole(AriaRole.Button, new() { Name = "Allow for 90 days" }).ClickAsync();
        await Expect(panel).ToContainTextAsync("Allows it until");
        await scene.Host.AskAsAssistantAsync("alex", "get_spending", """{"from":"2026-10","to":"2026-11"}""");
        await page.ReloadAsync();
        await Expect(panel.GetByRole(AriaRole.Row).Filter(new() { HasText = "Spending by category" })).ToContainTextAsync("1 Oct 2026 to 30 Nov 2026");

        await panel.GetByRole(AriaRole.Button, new() { Name = "Stop now" }).ClickAsync();
        await Expect(panel).ToContainTextAsync("Hasn't allowed it");
        await scene.Host.AskAsAssistantAsync("alex", "get_net_worth");
        await page.ReloadAsync();
        await Expect(panel.GetByRole(AriaRole.Row).Filter(new() { HasText = "Net worth" })).ToContainTextAsync("Refused");
    }
}
