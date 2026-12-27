using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>A savings account that became the home loan's offset part-way: from its kind, to the interest check, to the right day.</summary>
public sealed class OffsetDatesJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task An_account_becomes_an_offset_and_the_check_finds_since_when(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var savings = await scene.AddAccountAsync("Rainy day", AccountKind.Savings, 4_000_000);
        await scene.EnterLoanAsync(new() { RepaymentType = RepaymentType.PrincipalAndInterest });
        // $300,000 at 5.84% is $48.00 a night, and $41.60 with the $40,000 in it, as it is from 14 March: 13 nights of one and 18 of the other.
        foreach (var (month, cents) in new[] { (2, 148_800), (3, 134_400), (4, 137_280), (5, 124_800), (6, 128_960), (7, 124_800), (8, 128_960), (9, 128_960), (10, 124_800), (11, 128_960), (12, 124_800) })
        {
            foreach (var (moved, text) in new[] { (-cents, "Interest charged"), (cents, "Repayment") })
                await scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = scene.Loan.Id, Date = Scene.Day(new(2026, month, 1)), AmountCents = moved, Description = text });
        }

        var page = await scene.SignInAsync(javaScript, phone, phone ? ColorScheme.Dark : null);
        var main = page.GetByRole(AriaRole.Main);
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{savings.Id}");
        // The menu, or the same list where there are no scripts to need.
        await main.GetByText("Change", new() { Exact = true }).First.ClickAsync();
        await main.GetByRole(AriaRole.Link, new() { Name = "Change its details" }).First.ClickAsync();
        var over = javaScript ? page.Locator("#over") : main;
        await over.GetByLabel("Kind").SelectOptionAsync(nameof(AccountKind.Offset));
        await over.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();

        // It asks which loan and since when, and the day can wait.
        var offset = page.Locator("#offset");
        await Assertions.Expect(over.GetByText("This is an offset account now.")).ToBeVisibleAsync();
        await over.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Assertions.Expect(offset).ToContainTextAsync("Offset for Home loan");
        await offset.GetByRole(AriaRole.Link, new() { Name = "Home loan" }).ClickAsync();
        await main.GetByRole(AriaRole.Link, new() { Name = "Interest", Exact = true }).ClickAsync();

        await Assertions.Expect(main.GetByText("3 charges fit if Rainy day became an offset on 14 March 2026.")).ToBeVisibleAsync();
        await main.GetByRole(AriaRole.Link, new() { Name = "Set the day for Rainy day" }).ClickAsync();
        await Assertions.Expect(over.GetByLabel("First day as an offset (optional)").First).ToHaveValueAsync("2026-03-14");
        await over.GetByRole(AriaRole.Button, new() { Name = "Save days" }).ClickAsync();
        await Assertions.Expect(main.GetByText("charges that can be checked are right")).ToBeVisibleAsync();

        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{scene.Loan.Id}");
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/accounts/{scene.Loan.Id}/terms");
        await Assertions.Expect(main.GetByLabel("First day as an offset (optional) of Rainy day")).ToHaveValueAsync("2026-03-14");
        // An account that isn't ticked asks for no days.
        await main.GetByRole(AriaRole.Checkbox, new() { Name = "Rainy day" }).UncheckAsync();
        await Assertions.Expect(main.GetByLabel("First day as an offset (optional) of Rainy day")).ToBeHiddenAsync();
    }
}
