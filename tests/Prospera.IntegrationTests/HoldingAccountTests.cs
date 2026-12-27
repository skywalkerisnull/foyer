using System.Net;
using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// An account that money passes through on its way to a loan and bills, outside the budgets and in one: the two tables of
/// docs/superpowers/specs/2026-12-26-money-flow-design.md, "Holding accounts and the budget".
/// </summary>
[Collection(ProsperaCollection.Name)]
public sealed class HoldingAccountTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private BudgetScene scene = null!;
    private HttpClient browser = null!;
    private Account holding = null!, loan = null!;
    private Envelope parked = null!, homeLoan = null!, bills = null!;

    private string Page => $"/prospera/week/settings/accounts/{holding.Id}";

    public async ValueTask InitializeAsync()
    {
        scene = await BudgetScene.CreateAsync(fixture);
        var subject = ProsperaFixture.NewSubject("Kim");
        using var api = await fixture.ApiClientAsync(scene.Host, Prospera.Server.Auth.ProsperaRoles.Member, subject);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        browser = await ProsperaFixture.PageClientAsync(scene.Host, subject);
        (holding, loan) = (await AddAsync("Loan holding", AccountKind.Savings), await AddAsync("Home loan", AccountKind.Mortgage, -500_000_00));
        parked = (await scene.EnvelopeAsync(500_00, kind: EnvelopeKind.SetAside, account: holding, name: "Parked")).Envelope;
        homeLoan = (await scene.EnvelopeAsync(500_00, kind: EnvelopeKind.SetAside, account: loan, name: "Loan")).Envelope;
        (bills, var power) = await scene.EnvelopeAsync(100_00, kind: EnvelopeKind.SetAside, name: "Bills");
        // Everything in the week of Friday 25 December.
        await scene.TransferAsync(scene.Everyday, holding, Day(2026, 12, 21), 2_000_00);
        await scene.TransferAsync(holding, loan, Day(2026, 12, 22), 1_500_00);
        await scene.Home.SpendAsync(holding, Day(2026, 12, 23), -300_00, "Power", power.Id);
    }

    public async ValueTask DisposeAsync()
    {
        browser?.Dispose();
        await scene.DisposeAsync();
    }

    [Fact]
    public async Task Each_dollar_counts_once_when_it_is_parked_or_once_counted_for_what_it_pays()
    {
        Assert.Equal((2_000_00, 0, 0), await SpentAsync());

        var preview = await scene.Api.PreviewBudgetAccountAsync(holding.Id, true, Ct);

        Assert.Equal(BudgetScene.Joint, preview.BudgetId);
        Assert.Equal([parked.Id], preview.NamingEnvelopeIds);
        Assert.Equal(new HashSet<(string, long, long)> { (parked.Id, -2_000_00, 0), (homeLoan.Id, 0, -1_500_00), (bills.Id, 0, -300_00) }, preview.Changes.Select(c => (c.EnvelopeId, c.BeforeCents, c.AfterCents)).ToHashSet());
        Assert.All(preview.Changes, c => Assert.Equal((BudgetScene.Joint, LineKind.Envelope), (c.BudgetId, c.Kind)));
        Assert.Equal((2_000_00, 0, 0), await SpentAsync());   // asking changes nothing

        await scene.Api.SetBudgetAccountAsync(new() { AccountId = holding.Id, InBudget = true }, Ct);

        Assert.Equal((0, 1_500_00, 300_00), await SpentAsync());
        var back = await scene.Api.PreviewBudgetAccountAsync(holding.Id, false, Ct);
        Assert.Equal("", back.BudgetId);
        Assert.Contains(back.Changes, c => (c.EnvelopeId, c.BeforeCents, c.AfterCents) == (parked.Id, 0, -2_000_00));
        Assert.Empty((await scene.Api.PreviewBudgetAccountAsync(holding.Id, true, Ct)).Changes);
    }

    [Fact]
    public async Task What_a_persons_own_holding_account_changes_is_in_both_budgets()
    {
        var own = await scene.Home.AddAsync(AccountKind.Savings);
        await scene.TransferAsync(scene.AlexEveryday, own, Day(2026, 12, 21), 400_00);
        await scene.TransferAsync(own, scene.Everyday, Day(2026, 12, 22), 250_00);

        var changes = (await scene.Api.PreviewBudgetAccountAsync(own.Id, true, Ct)).Changes;

        // The joint budget had it as money back from something outside; now it is Alex's contribution, and Alex's own shows it too.
        Assert.Equal(
            [(BudgetScene.Joint, LineKind.ContributionIn, 0, 250_00), (BudgetScene.Joint, LineKind.NoEnvelope, 250_00, 0),
                (scene.Home.Alex.Id, LineKind.ContributionOut, 0, -250_00), (scene.Home.Alex.Id, LineKind.NoEnvelope, -400_00, 0)],
            changes.Select(c => (c.BudgetId, c.Kind, c.BeforeCents, c.AfterCents)));
    }

    [Fact]
    public async Task An_account_that_money_passes_through_is_suggested_until_someone_decides()
    {
        // One that keeps what it gets, one that gives it back, and one whose money is from outside.
        var (kept, returned, outside) = (await AddAsync("Rainy day", AccountKind.Savings), await AddAsync("Back", AccountKind.Savings), await AddAsync("Side work", AccountKind.Savings));
        await scene.TransferAsync(scene.Everyday, kept, Day(2026, 12, 1), 300_00);
        await scene.TransferAsync(scene.Everyday, returned, Day(2026, 12, 1), 300_00);
        await scene.TransferAsync(returned, scene.Everyday, Day(2026, 12, 8), 300_00);
        await scene.Home.SpendAsync(outside, Day(2026, 12, 1), 300_00);
        await scene.Home.SpendAsync(outside, Day(2026, 12, 2), -300_00);

        var suggested = Assert.Single(await scene.Api.SuggestBudgetAccountsAsync(Ct));

        Assert.Equal((holding.Id, BudgetScene.Joint, 2_000_00, 2_000_00, 1_800_00), (suggested.AccountId, suggested.BudgetId, suggested.InCents, suggested.FromBudgetsCents, suggested.PassedOnCents));
        var changes = (await scene.Home.ChangesAsync(holding.Id)).Count;
        Assert.Equal("", await scene.Api.SetBudgetAccountAsync(new() { AccountId = holding.Id }, Ct));
        Assert.Empty(await scene.Api.SuggestBudgetAccountsAsync(Ct));
        // Nothing counts differently, so there is nothing to say in the history either.
        Assert.Equal((2_000_00, 0, 0), await SpentAsync());
        Assert.Equal(changes, (await scene.Home.ChangesAsync(holding.Id)).Count);
        // It can still be counted.
        Assert.Equal(BudgetScene.Joint, await scene.Api.SetBudgetAccountAsync(new() { AccountId = holding.Id, InBudget = true }, Ct));
    }

    [Fact]
    public async Task What_cant_be_previewed_is_refused()
    {
        var super = await scene.Home.AddAsync(AccountKind.Super);
        await scene.Home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/budgets/accounts/{super.Id}/preview?in_budget=true").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await scene.Home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/budgets/accounts/{Guid.NewGuid()}/preview").AssertRefusedAsync(StatusCode.NotFound);
        using var page = await browser.GetAsync($"/prospera/week/settings/accounts/{super.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Fact]
    public async Task The_offer_leads_to_what_would_change_and_to_both_answers()
    {
        const string Offer = "Money passes through Loan holding. Count it in the joint budget, so each dollar counts for what it paid?";
        Assert.Contains("Money passes through Loan holding. Count it?", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains(Offer, await browser.ReadPageAsync("/prospera/week/settings"));
        Assert.Contains(Offer, await browser.ReadPageAsync("/prospera/flow"));
        Assert.DoesNotContain("Money passes through", await browser.ReadPageAsync("/prospera/week?date=2026-12-01"));

        var page = await browser.ReadPageAsync(Page);
        Assert.Contains("Counted in no budget.", page);
        Assert.Contains("$2,000.00", page);
        Assert.Contains("$1,500.00", page);
        Assert.Contains("An envelope names Loan holding.", page);
        Assert.Contains("Prospera won't ask about Loan holding again.", page);

        using var left = await browser.SendFormAsync(Page, Page + "/leave");
        Assert.Equal("/prospera/week/settings", left.Headers.Location!.OriginalString);
        Assert.DoesNotContain("Money passes through", await browser.ReadPageAsync("/prospera/week"));
        Assert.DoesNotContain(Offer, await browser.ReadPageAsync("/prospera/week/settings"));
        Assert.DoesNotContain("won't ask about", await browser.ReadPageAsync(Page));

        using var counted = await browser.SendFormAsync(Page, Page + "/count");
        Assert.Equal((0, 1_500_00, 300_00), await SpentAsync());
        Assert.Contains("Counted in the joint budget.", await browser.ReadPageAsync(Page));
        Assert.Contains("Counted in the joint budget.", await browser.ReadPageAsync($"/prospera/accounts/{holding.Id}"));
    }

    [Fact]
    public async Task A_loans_page_offers_the_account_that_really_pays_it()
    {
        const string Offer = "Its repayments come from Loan holding, but the forecast takes them from";
        var terms = new LoanTerms
        {
            Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1),
            RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 2, 1), PaidFromAccountId = scene.Everyday.Id, ChargeDay = 1,
        };
        await scene.Api.SetAccountTermsAsync(new() { AccountId = loan.Id, Loan = terms }, Ct);
        var url = $"/prospera/accounts/{loan.Id}";
        Assert.Contains(Offer, await browser.ReadPageAsync(url));

        using var saved = await browser.SendFormAsync(url, url + "/paid-from");

        Assert.Equal(url, saved.Headers.Location!.OriginalString);
        terms.PaidFromAccountId = holding.Id;
        var stored = (await scene.Api.GetAccountTermsAsync(loan.Id, Ct)).Loan;
        Assert.Equal((holding.Id, terms.TermEnds, 1), (stored.PaidFromAccountId, stored.TermEnds, stored.Rates.Count));
        Assert.DoesNotContain(Offer, await browser.ReadPageAsync(url));
    }

    /// <summary>What each envelope spent this week.</summary>
    private async Task<(long Parked, long Loan, long Bills)> SpentAsync()
    {
        var week = await scene.WeekAsync();
        Assert.Equal(0, week.NoEnvelopeCents);
        return (Of(parked), Of(homeLoan), Of(bills));

        long Of(Envelope envelope) => week.Envelopes.Single(e => e.EnvelopeId == envelope.Id).SpentCents;
    }

    private Task<Account> AddAsync(string name, AccountKind kind, long opening = 0)
    {
        var request = scene.Home.NewJointAccount(kind, opening);
        (request.Name, request.Source) = (name, BalanceSource.Transactions);
        return scene.Home.AddAsync(request);
    }
}
