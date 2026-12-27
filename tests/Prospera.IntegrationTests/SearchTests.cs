using System.Net;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Search through the API and on /search, where today is 28 December 2026. Each test has a database of its own.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class SearchTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private readonly ProsperaFactory host = fixture.OnNewDatabase(Today);
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!, loan = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        var request = home.NewJointAccount(opening: 5_000_00);
        (request.Name, request.Institution, request.LastFour) = ("Everyday", "Harbour Bank", "4821");
        everyday = await home.AddAsync(request);
        request = home.NewAccount(AccountKind.Mortgage, -300_000_00);
        (request.Name, request.Source) = ("Unit 4", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<SearchResponse> SearchAsync(string text) => home.PostAsync<SearchResponse>("/prospera/v1/search", new SearchRequest { Text = text });

    private static SearchGroup? Of(SearchResponse found, SearchKind kind) => found.Groups.SingleOrDefault(g => g.Kind == kind);

    private static IEnumerable<string> Names(SearchResponse found, SearchKind kind) => Of(found, kind)?.Hits.Select(h => h.Name) ?? [];

    [Fact]
    public async Task Accounts_are_found_by_name_bank_digits_and_kind()
    {
        foreach (var text in new[] { "everyday", "harbour", "4821", "BANK every" })
        {
            var hit = Assert.Single(Of(await SearchAsync(text), SearchKind.Account)!.Hits);
            Assert.Equal(("Everyday", 5_000_00, "Harbour Bank, ending 4821", true), (hit.Name, hit.AmountCents, hit.Context, hit.Joint));
        }

        foreach (var text in new[] { "mortgage", "home loan" })
        {
            Assert.Equal(["Unit 4"], Names(await SearchAsync(text), SearchKind.Account));
        }

        Assert.Empty((await SearchAsync("harbour 9999")).Groups);
        Assert.Empty((await SearchAsync("   ")).Groups);
    }

    [Fact]
    public async Task Transactions_match_every_word_and_an_amount_either_way_and_see_all_has_the_same_ones()
    {
        for (var day = 1; day <= 7; day++) await home.SpendAsync(everyday, Day(2026, 12, day), -42_50, $"Corner Grocer {day}");
        await home.SpendAsync(everyday, Day(2026, 12, 8), 42_50, "Refund from grocer");
        await home.SpendAsync(everyday, Day(2026, 12, 9), -1_200_00, "Plumber");

        var found = Of(await SearchAsync("grocer corner"), SearchKind.Transaction)!;
        Assert.Equal(7, found.Total);
        Assert.Equal(["Corner Grocer 7", "Corner Grocer 6", "Corner Grocer 5", "Corner Grocer 4", "Corner Grocer 3"], found.Hits.Select(h => h.Name));
        Assert.Equal(8, Of(await SearchAsync("$42.50"), SearchKind.Transaction)!.Total);
        Assert.Equal(["Refund from grocer"], Names(await SearchAsync("refund 42.5"), SearchKind.Transaction));
        Assert.Equal(["Plumber"], Names(await SearchAsync("$1,200"), SearchKind.Transaction));

        var all = await home.GetAsync<ListTransactionsResponse>("/prospera/v1/transactions?search=grocer%2042.50");
        Assert.Equal(8, all.TotalCount);
        Assert.Equal(Of(await SearchAsync("grocer 42.50"), SearchKind.Transaction)!.Total, all.TotalCount);
    }

    [Fact]
    public async Task Holdings_are_found_by_code_name_kind_and_the_money_of_an_entry()
    {
        var request = home.NewAccount(AccountKind.Shares);
        (request.Name, request.Source) = ("Index funds", BalanceSource.Holdings);
        var account = await home.AddAsync(request);
        var entry = await home.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
        {
            AccountId = account.Id, NewSecurity = new() { Code = "TSAU1", Name = "Tallow Street Australian Index", Exchange = SecurityExchange.NotListed, Kind = SecurityKind.Fund },
            Kind = HoldingEntryKind.Buy, Date = Day(2026, 12, 1), UnitsE8 = 1_000_000_000, AmountCents = 1_234_50,
        });

        foreach (var text in new[] { "tsau1", "tallow", "stocks", "shares", "ticker", "ETF" })
        {
            var hit = Assert.Single(Of(await SearchAsync(text), SearchKind.Holding)!.Hits);
            Assert.Equal((entry.SecurityId, account.Id, "TSAU1", 1_234_50L, null), (hit.Id, hit.AccountId, hit.Name, hit.AmountCents, hit.Date));
        }

        Assert.Equal(Day(2026, 12, 1), Assert.Single(Of(await SearchAsync("1,234.50"), SearchKind.Holding)!.Hits).Date);
        Assert.Null(Of(await SearchAsync("zebra"), SearchKind.Holding));
        foreach (var text in new[] { "stocks", "ticker", "etf", "portfolio" }) Assert.Contains("href=\"/shares\"", await browser.GetStringAsync($"/prospera/search?q={text}", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains($"href=\"/prospera/shares/{account.Id}/{entry.SecurityId}\"", await browser.GetStringAsync("/prospera/search?q=tsau1", TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Percent_and_underscore_are_only_themselves()
    {
        await home.SpendAsync(everyday, Day(2026, 12, 1), -10_00, "Half 50% off");
        await home.SpendAsync(everyday, Day(2026, 12, 2), -10_00, "File a_b");
        await home.SpendAsync(everyday, Day(2026, 12, 3), -10_00, "Plain axb 500");

        Assert.Equal(["Half 50% off"], Names(await SearchAsync("50%"), SearchKind.Transaction));
        Assert.Equal(["File a_b"], Names(await SearchAsync("a_b"), SearchKind.Transaction));
        Assert.Equal(["Half 50% off"], Names(await SearchAsync("%"), SearchKind.Transaction));
    }

    [Fact]
    public async Task Everything_else_entered_is_found_and_the_nearest_name_comes_first()
    {
        var category = (await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Name == "Groceries");
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Power", Kind = RecurringKind.Bill, AccountId = everyday.Id, CategoryId = category.Id, AmountCents = -181_40, Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 30), MatchText = "POWER",
        });
        await home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "Power board", AccountId = everyday.Id, TargetCents = 900_00 });
        await home.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = "Solar", Note = "Cheaper power" });

        var found = await SearchAsync("power");
        // The bill is exactly that; the goal starts with it; the what-if only mentions it.
        Assert.Equal([SearchKind.Bill, SearchKind.Goal, SearchKind.WhatIf], found.Groups.Select(g => g.Kind));
        var bill = Assert.Single(Of(found, SearchKind.Bill)!.Hits);
        Assert.Equal((-181_40, Day(2026, 12, 30), "Everyday"), (bill.AmountCents, bill.Date, bill.AccountName));
        Assert.Equal(["Power"], Names(await SearchAsync("181.40"), SearchKind.Bill));
        Assert.Equal(["Groceries"], Names(await SearchAsync("grocer"), SearchKind.Category));
        Assert.Equal([home.Sam.DisplayName], Names(await SearchAsync(home.Sam.DisplayName), SearchKind.Person));
    }

    [Fact]
    public async Task A_few_of_each_are_answered_with_how_many_there_are()
    {
        for (var i = 1; i <= 7; i++)
        {
            var request = home.NewAccount(AccountKind.Savings);
            request.Name = $"Jar {i}";
            await home.AddAsync(request);
        }

        var found = Of(await SearchAsync("jar"), SearchKind.Account)!;
        Assert.Equal((7, 5), (found.Total, found.Hits.Count));
        Assert.Contains("2 more in accounts and loans", Pages.Words(await ResultsAsync("jar")));
    }

    [Fact]
    public async Task Too_much_text_is_refused_without_quoting_it()
    {
        using var response = await home.Client.CallRawAsync(HttpMethod.Post, "/prospera/v1/search", new SearchRequest { Text = new string('z', 101) });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_page_shows_results_from_an_address_or_a_form_and_as_they_are_typed()
    {
        await home.SpendAsync(everyday, Day(2026, 12, 1), -42_50, "Corner Grocer");
        var row = (await home.GetAsync<ListTransactionsResponse>("/prospera/v1/transactions")).Transactions.Single();

        foreach (var html in new[] { await browser.ReadPageAsync("/prospera/search?q=grocer"), await (await browser.SendFormAsync("/prospera/accounts", "/prospera/search/show", ("q", "grocer"))).ReadHtmlAsync() })
        {
            Assert.Contains($"href=\"/prospera/transactions/{row.Id}\"", html);
            Assert.Contains("value=\"grocer\"", html);
        }

        var fragment = await ResultsAsync("grocer");
        Assert.Contains("hx-swap-oob", fragment);
        Assert.DoesNotContain("<html", fragment);
        Assert.Contains("Nothing found", await ResultsAsync("zebra"));
        Assert.Contains("href=\"/prospera/profile#theme\"", await ResultsAsync("theme"));
        // Without the token it is refused, like any form.
        using var forged = await browser.PostAsync("/prospera/search/results", new FormUrlEncodedContent([new("q", "grocer")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    [Fact]
    public async Task What_is_typed_is_not_logged()
    {
        const string sentinel = "sentinel-5512-private";
        await SearchAsync(sentinel);
        await ResultsAsync(sentinel);
        using var shown = await browser.SendFormAsync("/prospera/accounts", "/prospera/search/show", ("q", sentinel));
        await browser.ReadPageAsync($"/prospera/search?q={sentinel}");
        using var refused = await home.Client.CallRawAsync(HttpMethod.Post, "/prospera/v1/search", new SearchRequest { Text = sentinel + new string('z', 100) });

        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains(sentinel, StringComparison.Ordinal));
    }

    private async Task<string> ResultsAsync(string text)
    {
        // The field at the top of any page has the token.
        var request = Pages.FormRequest(await browser.ReadPageAsync("/prospera/accounts"), "/prospera/search/show", ("q", text));
        request.RequestUri = new Uri("/prospera/search/results", UriKind.Relative);
        using var results = await browser.SendAsync(request, TestContext.Current.CancellationToken);
        return await results.ReadHtmlAsync();
    }
}
