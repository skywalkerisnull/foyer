using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>On a phone, someone says what a payment was. One that the forecast left out will happen again, that is taken back, and in the transaction's panel it was a one-off.</summary>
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

        Task OpenFoldsAsync() => OpenAsync(panel);
    }

    /// <summary>The scene's records begin in September, too late to tell. Whoever bought the car says so at that place, takes it back, and says the other.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_short_records_what_nobody_can_tell_is_said_by_a_tap(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var car = await scene.SpendAsync(new(2026, 12, 4), -24_000_00, "Any Dealer", "");
        var page = await scene.SignInAsync(javaScript, phone: true);
        var panel = page.Locator("#panel");
        const string Which = "$24,000.00 on 4 December 2026";
        var (oneOff, again) = (Named("One-off: " + Which), Named("Will happen again: " + Which));

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/forecast/details");
        await Expect(page.Locator("[data-later]")).ToHaveCountAsync(0);
        await OpenAsync(panel);
        await BigEnoughAsync(oneOff);
        await BigEnoughAsync(again);
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
        await oneOff.ClickAsync();

        await Expect(panel.GetByText("One-off, so it isn't repeated")).ToBeVisibleAsync();
        await Expect(oneOff).ToHaveCountAsync(0);
        await Expect(again).ToHaveCountAsync(0);
        await Named("Undo one-off: " + Which).ClickAsync();
        await Expect(panel.GetByRole(AriaRole.Heading, new() { Name = "What was said" })).ToHaveCountAsync(0);

        // The figures are worked out again, and the folds come with them.
        await Expect(page.Locator("[data-later]")).ToHaveCountAsync(0);
        await OpenAsync(panel);
        await again.ClickAsync();
        await Expect(Named("Undo will happen again: " + Which)).ToBeVisibleAsync();
        await Expect(oneOff).ToHaveCountAsync(0);
        Assert.Equal(PaymentAnswerKind.Again, (await scene.Api.CallAsync<PaymentAnswer>(HttpMethod.Get, $"/prospera/v1/transactions/{car.Id}/answer")).Kind);

        ILocator Named(string name) => panel.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    /// <summary>Without scripts the folds are opened by hand.</summary>
    private static async Task OpenAsync(ILocator panel)
    {
        foreach (var fold in await panel.Locator("details:not([open]) > summary").AllAsync())
        {
            if (await fold.IsVisibleAsync()) await fold.ClickAsync();
        }
    }

    private static async Task BigEnoughAsync(ILocator button)
    {
        await Expect(button).ToBeVisibleAsync();
        var box = await button.BoundingBoxAsync();
        Assert.True(box is { Width: >= 44, Height: >= 44 }, $"{box?.Width} by {box?.Height}");
    }
}
