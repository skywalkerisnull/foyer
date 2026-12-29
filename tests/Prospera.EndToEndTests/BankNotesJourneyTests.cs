using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>The rates and offset accounts in a bank's notes, on a phone: from the offer, less a wrong one, to the loan's terms and back.</summary>
public sealed class BankNotesJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task What_the_banks_notes_give_is_looked_at_used_and_undone()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.EnterLoanAsync(new() { RepaymentType = RepaymentType.PrincipalAndInterest });
        // $300,000 is $48.00 a night at 5.84% and $42.00 at 5.11%, and that is $36.40 with the $40,000 in Holidays and $33.60 with the
        // $20,000 in Pay account too. So September is 30 nights of $42.00, October 31 of $36.40 and November 30 of $33.60.
        foreach (var (month, cents) in new[] { (2, 148_800), (3, 134_400), (4, 148_800), (5, 144_000), (6, 148_800), (7, 144_000), (8, 148_800), (9, 148_800), (10, 126_000), (11, 112_840), (12, 100_800) })
        {
            await AddAsync(scene.Loan, new(2026, month, 1), -cents, "Interest charged");
            await AddAsync(scene.Loan, new(2026, month, 1), cents, "Repayment");
        }

        // Their records go on past the last charge, so that it can be checked.
        var (holidays, pay, _) = await scene.BankNotesAsync();
        foreach (var account in new[] { holidays, pay }) await AddAsync(account, new(2026, 12, 2), 100, "Interest paid");

        var page = await scene.SignInAsync(phone: true);
        var loan = $"{scene.Host.BaseUrl}/prospera/accounts/{scene.Loan.Id}";
        await page.GotoAsync(loan);
        var (notes, facts) = (page.Locator("#bank-notes"), page.GetByRole(AriaRole.Region, new() { Name = "The loan", Exact = true }));

        // The accounts are named before anything is opened.
        await Assertions.Expect(notes).ToContainTextAsync("Your bank's notes give this loan 1 rate and 2 offset accounts you don't have: Holidays and Pay account.");
        await Assertions.Expect(notes).ToContainTextAsync("go by 5.11% now and 2 offset accounts, and all 11 past charges agree.");
        await Assertions.Expect(facts).ToContainTextAsync("5.84% a year");
        var (rate, wrong) = (notes.GetByRole(AriaRole.Checkbox, new() { Name = "5.11% from 1 Sep" }), notes.GetByRole(AriaRole.Checkbox, new() { Name = "Pay account" }));
        await Assertions.Expect(wrong).ToBeHiddenAsync();
        await NothingSidewaysAsync();

        await notes.GetByText("Choose what to use").ClickAsync();
        await Assertions.Expect(rate).ToBeCheckedAsync();
        await Assertions.Expect(wrong).ToBeCheckedAsync();
        await NothingSidewaysAsync();
        await wrong.UncheckAsync();
        await notes.GetByRole(AriaRole.Button, new() { Name = "Work it out for these" }).ClickAsync();

        // The choice stays open, as it was made, and nothing is changed yet.
        await Assertions.Expect(notes).ToContainTextAsync("go by 5.11% now and 1 offset account, and 10 of 11 past charges agree.");
        await Assertions.Expect(wrong).ToBeVisibleAsync();
        await Assertions.Expect(wrong).Not.ToBeCheckedAsync();
        await Assertions.Expect(rate).ToBeCheckedAsync();
        await Assertions.Expect(facts).ToContainTextAsync("5.84% a year");
        await NothingSidewaysAsync();

        await notes.GetByRole(AriaRole.Button, new() { Name = "Use what is ticked" }).ClickAsync();
        await Assertions.Expect(notes).ToContainTextAsync("1 rate and 1 offset account added from your bank's notes: Holidays. The rate is 5.11% now, and 10 of 11 past charges agree.");
        await Assertions.Expect(facts).ToContainTextAsync("5.11% a year");
        await Assertions.Expect(facts.GetByRole(AriaRole.Link, new() { Name = "Holidays" })).ToBeVisibleAsync();
        await Assertions.Expect(facts.GetByRole(AriaRole.Link, new() { Name = "Pay account" })).ToHaveCountAsync(0);
        await NothingSidewaysAsync();

        await notes.GetByRole(AriaRole.Button, new() { Name = "Undo", Exact = true }).ClickAsync();
        await Assertions.Expect(notes).ToContainTextAsync("The loan's rates and offset accounts are as they were.");
        await Assertions.Expect(facts).ToContainTextAsync("5.84% a year");
        await Assertions.Expect(facts.GetByRole(AriaRole.Link, new() { Name = "Holidays" })).ToHaveCountAsync(0);
        await NothingSidewaysAsync();

        // It was answered, so it isn't offered again, but it can still be used from where the page says it is.
        await notes.GetByRole(AriaRole.Link, new() { Name = "What it goes by" }).ClickAsync();
        var kept = page.Locator("#forecast");
        await kept.GetByText("What it goes by").ClickAsync();
        await kept.GetByText("Choose what to use").ClickAsync();
        await kept.GetByRole(AriaRole.Checkbox, new() { Name = "Pay account" }).UncheckAsync();
        await kept.GetByRole(AriaRole.Button, new() { Name = "Work it out for these" }).ClickAsync();
        await Assertions.Expect(kept).ToContainTextAsync("go by 5.11% now and 1 offset account, and 10 of 11 past charges agree.");
        await Assertions.Expect(kept.GetByRole(AriaRole.Checkbox, new() { Name = "Pay account" })).Not.ToBeCheckedAsync();
        await NothingSidewaysAsync();
        await kept.GetByRole(AriaRole.Button, new() { Name = "Use what is ticked" }).ClickAsync();
        await Assertions.Expect(notes).ToContainTextAsync("1 rate and 1 offset account added from your bank's notes: Holidays.");
        await Assertions.Expect(facts).ToContainTextAsync("5.11% a year");

        Task<Transaction> AddAsync(Account account, DateOnly day, long cents, string text) =>
            scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Scene.Day(day), AmountCents = cents, Description = text });

        async Task NothingSidewaysAsync()
        {
            await page.FiguresAsync();
            Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
        }
    }
}
