using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>On a phone, someone says that a payment the forecast left out will happen again, takes it back, and says in the transaction's panel that it was a one-off.</summary>
public sealed class AnswerJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_left_out_is_put_right_by_a_tap_and_back(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        // Only with records of most of a year can a payment be told from what comes now and then.
        await scene.SpendAsync(new(2026, 1, 5), -20_00, "Any Shop", "");
        var car = await scene.SpendAsync(new(2026, 12, 4), -24_000_00, "Any Dealer", "");
        var page = await scene.SignInAsync(javaScript, phone: true);
        var panel = page.Locator("#panel");

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast/details");
        await Expect(page.Locator("[data-later]")).ToHaveCountAsync(0);
        await OpenFoldsAsync();
        var again = panel.GetByRole(AriaRole.Button, new() { Name = "Will happen again: $24,000.00 on 4 December 2026", Exact = true });
        await BigEnoughAsync(again);
        await again.ClickAsync();

        await Expect(panel.GetByRole(AriaRole.Heading, new() { Name = "What was said" })).ToBeVisibleAsync();
        await Expect(panel.GetByText("Will happen again: $")).ToBeVisibleAsync();
        await Expect(again).ToHaveCountAsync(0);
        var undo = panel.GetByRole(AriaRole.Button, new() { Name = "Undo will happen again: $24,000.00 on 4 December 2026" });
        await BigEnoughAsync(undo);
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
        await undo.ClickAsync();
        await Expect(panel.GetByRole(AriaRole.Heading, new() { Name = "What was said" })).ToHaveCountAsync(0);

        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/transactions/{car.Id}");
        var oneOff = panel.GetByRole(AriaRole.Button, new() { Name = "One-off: Any Dealer", Exact = true });
        await BigEnoughAsync(oneOff);
        await oneOff.ClickAsync();
        await Expect(panel.GetByRole(AriaRole.Button, new() { Name = "Undo one-off: Any Dealer" })).ToBeVisibleAsync();
        await Expect(oneOff).ToHaveCountAsync(0);
        Assert.Equal(PaymentAnswerKind.OneOff, (await scene.Api.CallAsync<PaymentAnswer>(HttpMethod.Get, $"/prospera/v1/transactions/{car.Id}/answer")).Kind);

        // Without scripts they are opened by hand.
        async Task OpenFoldsAsync()
        {
            foreach (var fold in await panel.Locator("details:not([open]) > summary").AllAsync())
            {
                if (await fold.IsVisibleAsync()) await fold.ClickAsync();
            }
        }

        static async Task BigEnoughAsync(ILocator button)
        {
            await Expect(button).ToBeVisibleAsync();
            var box = await button.BoundingBoxAsync();
            Assert.True(box is { Width: >= 44, Height: >= 44 }, $"{box?.Width} by {box?.Height}");
        }
    }
}
