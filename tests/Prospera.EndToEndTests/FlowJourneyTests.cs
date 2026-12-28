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

        await page.Locator("nav.tabs a", new() { HasText = "Activity" }).ClickAsync();
        await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = "Money flow" }).Locator("visible=true").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "December 2026, so far" })).ToBeVisibleAsync();
        var picture = page.Locator(".flow-picture > svg");
        // The whole way, an account a line.
        await Assertions.Expect(page.Locator(".flow-line")).ToHaveCountAsync(3);
        if (phone) await Assertions.Expect(picture).ToBeHiddenAsync();
        else
        {
            await Assertions.Expect(picture).ToBeVisibleAsync();
            await Assertions.Expect(picture.Locator("a", new() { HasText = "Everyday to Loan holding: $2,100.00, 1 transfer, 19 Dec" })).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex($"account_id={scene.Everyday.Id}"));
        }

        // From account to account, down the page. Each opens as it is reached.
        await Card(scene.Everyday).Locator("summary").ClickAsync();
        await Card(scene.Everyday).GetByRole(AriaRole.Link, new() { Name = "to Loan holding" }).ClickAsync();
        await page.WaitForURLAsync($"**/flow#flow-{holding.Id}-sums");
        await Assertions.Expect(Card(holding)).ToBeInViewportAsync();
        await Assertions.Expect(Card(holding).Locator(".flow-ended td")).ToContainTextAsync("$150.00");
        await Card(holding).GetByRole(AriaRole.Link, new() { Name = "to Home loan" }).ClickAsync();
        await Assertions.Expect(Card(scene.Loan).Locator(".flow-ended")).ToBeVisibleAsync();

        // The same money from one pay to the next.
        var period = page.Locator("details.flow-by", new() { HasText = "Period:" });
        await Assertions.Expect(period.Locator("summary")).ToHaveTextAsync("Period: calendar month");
        await period.Locator("summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Employer Pay", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "11 Dec 2026 to today" })).ToBeVisibleAsync();
        await Assertions.Expect(period.Locator("summary")).ToHaveTextAsync("Period: from one pay to the next");
        await page.GetByRole(AriaRole.Link, new() { Name = "Pay before" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "27 Nov 2026 to 10 Dec 2026" })).ToBeVisibleAsync();

        // One account, followed on. The period is kept.
        await page.GetByRole(AriaRole.Link, new() { Name = "Latest pay" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "11 Dec 2026 to today" })).ToBeVisibleAsync();
        await page.Locator(".flow-by summary", new() { HasText = "Account:" }).ClickAsync();
        await page.Locator(".flow-by").GetByRole(AriaRole.Link, new() { Name = holding.Name, Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = $"{holding.Name}, 11 Dec 2026 to today" })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".flow-line")).ToHaveCountAsync(2);
        await Assertions.Expect(Card(holding).GetByRole(AriaRole.Link, new() { Name = "to Home loan" })).ToBeVisibleAsync();

        ILocator Card(Account account) => page.Locator("#flow-" + account.Id);
    }
}
