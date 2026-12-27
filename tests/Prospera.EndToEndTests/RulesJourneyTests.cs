using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Categories and rules on a phone: a row opens its panel, and the order changes without dragging.</summary>
public sealed class RulesJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task Rules_change_places_by_keyboard_and_by_a_typed_place()
    {
        await using var scene = await Scene.StartAsync(fixture);
        foreach (var text in new[] { "Second", "Third" }) await scene.Api.CallAsync<CategoryRule>(HttpMethod.Post, "/prospera/v1/rules", new CreateRuleRequest { Text = text, CategoryId = scene.Category("Groceries") });
        var page = await scene.SignInAsync(phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/categories?view=rules");
        var names = page.Locator("#rules a.row-name");
        await Expect(names).ToHaveTextAsync(["Corner Grocer", "Second", "Third"]);

        // The focus stays on the menu of the rule that moved, so it can be moved again.
        await page.GetByRole(AriaRole.Button, new() { Name = "More for rule 3, Third" }).FocusAsync();
        foreach (var place in new[] { 2, 1 })
        {
            await page.Keyboard.PressAsync("Enter");
            await page.Locator(".menu:popover-open").GetByRole(AriaRole.Button, new() { Name = "Move up" }).FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = $"More for rule {place}, Third" })).ToBeFocusedAsync();
        }

        await Expect(names).ToHaveTextAsync(["Third", "Corner Grocer", "Second"]);

        await page.OpenPanelAsync("Third");
        await page.Locator("#panel").GetByLabel("Place in the order").FillAsync("2");
        await page.Locator("#panel").GetByRole(AriaRole.Button, new() { Name = "Save rule" }).ClickAsync();
        await Expect(names).ToHaveTextAsync(["Corner Grocer", "Third", "Second"]);

        await page.OpenPanelAsync("Second");
        await page.OpenPanelAsync("Delete rule");
        await page.Locator("#panel").GetByRole(AriaRole.Button, new() { Name = "Delete rule" }).ClickAsync();
        await Expect(names).ToHaveTextAsync(["Corner Grocer", "Third"]);
        await Expect(page.Locator("#over")).Not.ToHaveAttributeAsync("open", "");
    }
}
