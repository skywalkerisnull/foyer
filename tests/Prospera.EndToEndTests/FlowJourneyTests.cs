using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>Following pay through a holding account to a loan, on a phone by the cards and on a desktop by the picture.</summary>
public sealed class FlowJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Money_is_followed_from_the_pay_to_the_loan(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var holding = await scene.AddAccountAsync("Loan holding", AccountKind.Savings, 5_000);
        await scene.TransferAsync(scene.Everyday, holding, new(2026, 12, 19), 210_000);
        await scene.TransferAsync(holding, scene.Loan, new(2026, 12, 21), 200_000);
        var page = await scene.SignInAsync(javaScript, phone);

        await page.Locator(".nav-link", new() { HasText = "Activity" }).ClickAsync();
        await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = "Money flow" }).Locator("visible=true").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "December 2026, so far" })).ToBeVisibleAsync();
        var (picture, route) = (page.Locator(".flow-picture > svg"), page.Locator(".flow-route"));
        if (phone)
        {
            await Assertions.Expect(picture).ToBeHiddenAsync();
            // The whole way in short, each line leading to its card.
            await Assertions.Expect(route.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(3);
            await route.GetByRole(AriaRole.Link, new() { Name = "Loan holding" }).ClickAsync();
            await Assertions.Expect(Card(holding)).ToBeInViewportAsync();
        }
        else
        {
            await Assertions.Expect(picture).ToBeVisibleAsync();
            await Assertions.Expect(route).ToBeHiddenAsync();
            await Assertions.Expect(picture.Locator("a", new() { HasText = "Everyday to Loan holding: $2,100.00, 1 transfer, 19 Dec" })).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex($"account_id={scene.Everyday.Id}"));
        }

        // From card to card, down the page.
        await Card(scene.Everyday).GetByRole(AriaRole.Link, new() { Name = "to Loan holding" }).ClickAsync();
        await page.WaitForURLAsync($"**/flow#flow-{holding.Id}");
        await Assertions.Expect(Card(holding)).ToBeInViewportAsync();
        await Assertions.Expect(Card(holding).Locator(".flow-ended td")).ToContainTextAsync("$150.00");
        await Card(holding).GetByRole(AriaRole.Link, new() { Name = "to Home loan" }).ClickAsync();
        // It only received money, so it is one line that opens.
        await Assertions.Expect(Card(scene.Loan).Locator("summary")).ToBeInViewportAsync();
        await Assertions.Expect(Card(scene.Loan).Locator(".flow-ended")).ToBeHiddenAsync();
        await Card(scene.Loan).Locator("summary").ClickAsync();
        await Assertions.Expect(Card(scene.Loan).Locator(".flow-ended")).ToBeVisibleAsync();

        // The same money from one pay to the next.
        await page.GetByRole(AriaRole.Link, new() { Name = "Employer Pay", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "11 Dec 2026 to today" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Pay before" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "27 Nov 2026 to 10 Dec 2026" })).ToBeVisibleAsync();

        ILocator Card(Account account) => page.Locator("#flow-" + account.Id);
    }
}
