using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Reconciling in a browser with scripts, where a tick replaces only parts of the page.</summary>
public sealed class ReconcileJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task The_statement_can_be_changed_and_discarded_straight_after_a_tick()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.Api.CallAsync<Reconciliation>(HttpMethod.Post, $"/prospera/v1/accounts/{scene.Everyday.Id}/reconciliation",
            new StartReconciliationRequest { StatementDate = Scene.Day(Scene.Today), ClosingCents = 100 });
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{scene.Everyday.Id}/reconcile");
        var ticks = page.Locator(".rec-tick");

        await ticks.First.ClickAsync();
        await Assertions.Expect(ticks.First).ToHaveAttributeAsync("aria-pressed", "true");
        await page.GetByRole(AriaRole.Link, new() { Name = "Change the statement" }).ClickAsync();
        await page.GetByLabel("Closing balance").FillAsync("2");
        await page.ClickAsync("button:text-is('Save statement')");
        await Assertions.Expect(page.Locator("#rec-bar")).ToContainTextAsync("$2.00");

        await ticks.Nth(1).ClickAsync();
        await Assertions.Expect(ticks.Nth(1)).ToHaveAttributeAsync("aria-pressed", "true");
        await page.GetByRole(AriaRole.Link, new() { Name = "Discard" }).ClickAsync();
        await page.ClickAsync("#over button:text-is('Discard')");
        await Assertions.Expect(page.GetByLabel("Statement closing date")).ToBeVisibleAsync();
        await Assertions.Expect(ticks).ToHaveCountAsync(0);
    }
}
