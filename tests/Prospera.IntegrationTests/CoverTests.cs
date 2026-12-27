using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Accounts that won't cover what is due from them, on Friday 25 December 2026.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class CoverTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private BudgetScene scene = null!;
    private HttpClient browser = null!;
    private Account holding = null!;

    public async ValueTask InitializeAsync()
    {
        scene = await BudgetScene.CreateAsync(fixture);
        var subject = ProsperaFixture.NewSubject("Kim");
        using var api = await fixture.ApiClientAsync(scene.Host, ProsperaRoles.Member, subject);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        browser = await ProsperaFixture.PageClientAsync(scene.Host, subject);
        var request = scene.Home.NewJointAccount(AccountKind.Savings, 1_793_80);
        (request.Name, request.Source) = ("Bills holding", BalanceSource.Transactions);
        holding = await scene.Home.AddAsync(request);
        var category = (await scene.Home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.First(c => c.Kind == CategoryKind.Spending).Id;
        await scene.ItemAsync("Energy", RecurringKind.Bill, holding, -391_20, Day(2027, 1, 5), categoryId: category);
        await scene.ItemAsync("Home insurance", RecurringKind.Bill, holding, -1_767_01, Day(2027, 1, 14), Frequency.Yearly, categoryId: category);
    }

    public async ValueTask DisposeAsync()
    {
        browser?.Dispose();
        await scene.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_account_that_runs_dry_before_its_top_up_is_said_wherever_it_matters(bool counted)
    {
        await scene.ItemAsync("Bills money", RecurringKind.Transfer, scene.Everyday, -1_900_00, Day(2027, 1, 15), other: holding);
        // The everyday account has enough for its own.
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 1), 2_000_00);
        if (counted) await scene.Api.SetBudgetAccountAsync(new() { AccountId = holding.Id, InBudget = true }, Ct);

        var shortfall = Assert.Single(await scene.Api.ListAccountShortfallsAsync(Ct));

        Assert.Equal((holding.Id, BudgetScene.Joint, 1_793_80, 364_41), (shortfall.AccountId, shortfall.BudgetId, shortfall.BalanceCents, shortfall.ShortCents));
        Assert.Equal((Day(2027, 1, 14), Day(2027, 1, 14)), (shortfall.ShortFrom, shortfall.LowestOn));
        Assert.Equal(("Bills money", 1_900_00, Day(2027, 1, 15)), (shortfall.NextTopUp.Name, shortfall.NextTopUp.AmountCents, shortfall.NextTopUp.Due));
        const string Words = "Bills holding is $364.41 short for Home insurance on 14 Jan.</strong> Its next top-up is $1,900.00 on 15 Jan.";
        // This week says it in a line, and its panel works it out.
        Assert.Contains("Bills holding is $364.41 short for Home insurance on 14 Jan.", await browser.ReadPageAsync("/prospera/week"));
        foreach (var url in new[] { "/prospera/week/safe", "/prospera/week/safe?view=month", "/prospera/flow", $"/prospera/accounts/{holding.Id}/cover" })
        {
            var page = await browser.ReadPageAsync(url);
            Assert.Contains(Words, page);
            Assert.Contains("An estimate from your own figures and the assumptions shown.", page);
        }

        // The account's own page says so in a line, which leads to it.
        Assert.Contains($"href=\"/prospera/accounts/{holding.Id}/cover\"", await browser.ReadPageAsync($"/prospera/accounts/{holding.Id}"));
        Assert.DoesNotContain("/cover\"", await browser.ReadPageAsync($"/prospera/accounts/{scene.Everyday.Id}"));

        // It is about now, and about these accounts.
        foreach (var url in new[] { "/prospera/week?date=2026-12-01", "/prospera/week/safe?date=2026-12-01", "/prospera/flow?date=2026-11-01", $"/prospera/accounts/{scene.Everyday.Id}" }) Assert.DoesNotContain("Not enough for what is due", await browser.ReadPageAsync(url));

        await scene.Home.SpendAsync(holding, Day(2026, 12, 24), 364_41);
        Assert.Empty(await scene.Api.ListAccountShortfallsAsync(Ct));
        Assert.DoesNotContain("$364.41 short", await browser.ReadPageAsync("/prospera/week"));
        Assert.DoesNotContain("Not enough for what is due", await browser.ReadPageAsync("/prospera/week/safe"));
    }

    [Fact]
    public async Task A_top_up_that_was_due_and_not_seen_is_said_and_not_counted()
    {
        await scene.ItemAsync("Bills money", RecurringKind.Transfer, scene.Everyday, -1_900_00, Day(2026, 12, 21), Frequency.Yearly, holding);

        var shortfall = (await scene.Api.ListAccountShortfallsAsync(Ct)).Single(s => s.AccountId == holding.Id);
        Assert.Equal((364_41, null, "Bills money"), (shortfall.ShortCents, shortfall.NextTopUp, Assert.Single(shortfall.Awaited).Name));
        Assert.Contains("Bills money ($1,900.00) was due on 21 Dec and hasn't been seen, so it isn't counted. No top-up is planned in the next five weeks.", await browser.ReadPageAsync($"/prospera/accounts/{holding.Id}/cover"));

        // Seen leaving the everyday account, it still isn't here. Then it is.
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 21), -1_900_00, "Bills money");
        shortfall = (await scene.Api.ListAccountShortfallsAsync(Ct)).Single(s => s.AccountId == holding.Id);
        Assert.True(Assert.Single(shortfall.Awaited).OtherAccountHasIt);
        Assert.Contains("Bills money ($1,900.00) was sent and isn't here yet", await browser.ReadPageAsync($"/prospera/accounts/{holding.Id}/cover"));
        await scene.Home.SpendAsync(holding, Day(2026, 12, 22), 1_900_00, "Bills money");
        Assert.DoesNotContain(await scene.Api.ListAccountShortfallsAsync(Ct), s => s.AccountId == holding.Id);
    }
}
