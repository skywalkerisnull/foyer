using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class TransactionApiTests(ProsperaFixture fixture)
{
    /// <summary>One transaction of -$1.00 on 1 February 2026, from a bank file.</summary>
    private static async Task ImportedAsync(Household home, Account account, string description)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
        {
            AccountId = account.Id, FileName = "bank.csv", Content = Google.Protobuf.ByteString.CopyFromUtf8($"01/02/2026,-1.00,{description}\n"),
        });
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    [Fact]
    public async Task Balance_is_opening_plus_transactions()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 1000);
        await home.SpendAsync(account, Day(2026, 1, 1), -300);
        await home.SpendAsync(account, Day(2026, 3, 1), 50);
        await home.SpendAsync(account, Day(2026, 3, 1), 50);

        Assert.Equal(800, (await home.AccountAsync(account.Id)).BalanceCents);
        Assert.Equal(800, (await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts.Single(a => a.Id == account.Id).BalanceCents);
        await home.RecordAsync(account, Day(2026, 1, 1), 0);
        await home.RecordAsync(account, Day(2026, 2, 1), 0);
        await home.RecordAsync(account, Day(2026, 3, 1), 0);
        var values = (await home.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{account.Id}/values")).Values;
        Assert.Equal([800, 700, 700], values.Select(v => v.CalculatedCents));
    }

    [Fact]
    public async Task Imported_fields_cannot_change()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        await ImportedAsync(home, account, "Bank text");
        var row = Assert.Single(await home.TransactionsAsync(account));
        Assert.True(row.Imported);
        var url = $"/prospera/v1/transactions/{row.Id}";

        foreach (var edit in new UpdateTransactionRequest[] { new() { Date = Day(2026, 2, 2) }, new() { AmountCents = -101 }, new() { Description = "Other" } })
        {
            edit.Version = row.Version;
            await home.Client.CallRawAsync(HttpMethod.Patch, url, edit).AssertRefusedAsync(StatusCode.FailedPrecondition);
        }

        await home.DeleteRawAsync(url).AssertRefusedAsync(StatusCode.FailedPrecondition);
        // The same values again are no change, and the category and note are the household's own.
        var saved = await home.Client.CallAsync<Transaction>(HttpMethod.Patch, url, new UpdateTransactionRequest
        {
            Version = row.Version, Date = row.Date, AmountCents = row.AmountCents, Description = row.Description, CategoryId = category.Id, Note = "Ours\nonly",
        });
        Assert.Equal((category.Id, "Ours\nonly", false), (saved.CategoryId, saved.Note, saved.CategorisedByRule));
        await home.Client.CallRawAsync(HttpMethod.Patch, url, new UpdateTransactionRequest { Version = row.Version, Note = "Late" }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Manual_transactions_can_be_changed_and_deleted_and_are_recorded()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var first = await home.SpendAsync(account, Day(2026, 2, 1), -100, "Same");
        var second = await home.SpendAsync(account, Day(2026, 2, 2), -100, "Same");

        // Made identical to the first: both are kept.
        var changed = await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{second.Id}",
            new UpdateTransactionRequest { Version = second.Version, Date = Day(2026, 2, 1), CategoryId = category.Id });
        Assert.Equal(first.Date, changed.Date);
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { second.Id } });
        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/prospera/v1/transactions/{second.Id}");

        Assert.Equal(first.Id, Assert.Single(await home.TransactionsAsync(account)).Id);
        var changes = await home.ChangesAsync(second.Id);
        Assert.Equal(["deleted", "changed", "created"], changes.Select(c => c.Action));
        Assert.Equal("date", Assert.Single(changes[1].Fields).Field); // the category isn't recorded
    }

    [Fact]
    public async Task Manual_transaction_before_opening_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var row = await home.SpendAsync(account, Day(2026, 1, 1), -1);

        await home.PostRawAsync("/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Day(2025, 12, 31), AmountCents = 1, Description = "Early" })
            .AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.Client.CallRawAsync(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", new UpdateTransactionRequest { Version = row.Version, Date = Day(2025, 12, 31) })
            .AssertRefusedAsync(StatusCode.InvalidArgument);
        var edit = Edit(await home.AccountAsync(account.Id));
        edit.OpeningDate = Day(2026, 1, 2);
        await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}", edit).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Value_account_refuses_transactions()
    {
        using var home = await CreateAsync(fixture);
        var fund = await home.AddAsync(AccountKind.Super);

        await home.PostRawAsync("/prospera/v1/transactions", new CreateTransactionRequest { AccountId = fund.Id, Date = Day(2026, 2, 1), AmountCents = 1, Description = "No" })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Closed_account_refuses_every_change_to_its_transactions()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 5);
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -5);
        var category = await home.AddCategoryAsync();
        await home.CloseAsync(account);

        await home.Client.CallRawAsync(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", new UpdateTransactionRequest { Version = row.Version, Note = "x" }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync($"/prospera/v1/transactions/{row.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = category.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Day(2026, 2, 1), AmountCents = 1, Description = "x" }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal(row, Assert.Single(await home.TransactionsAsync(account)));
    }

    [Fact]
    public async Task Closing_and_adding_at_once_never_leaves_a_closed_account_with_a_balance()
    {
        using var home = await CreateAsync(fixture);
        for (var i = 0; i < 10; i++)
        {
            var account = await home.AddAsync();
            var answers = await Task.WhenAll(
                home.PostRawAsync($"/prospera/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version }),
                home.PostRawAsync("/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Day(2026, 2, 1), AmountCents = 1, Description = "x" }));

            Assert.Single(answers, a => a.IsSuccessStatusCode);
        }
    }

    [Fact]
    public async Task Paging_neither_repeats_nor_skips()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        // Many on one day, so pages end in the middle of it.
        var added = new List<string>();
        for (var i = 0; i < 120; i++) added.Add((await home.SpendAsync(account, Day(2026, 2, 1 + (i / 70)), -100)).Id);

        var seen = new List<Transaction>();
        var token = "";
        do
        {
            var page = await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}&page_token={Uri.EscapeDataString(token)}");
            Assert.InRange(page.Transactions.Count, 1, 50);
            if (seen.Count == 50) await home.SpendAsync(account, Day(2026, 3, 1), -1); // newer: must not push rows onto the next page
            seen.AddRange(page.Transactions);
            token = page.NextPageToken;
        }
        while (token.Length > 0);

        Assert.Equal(added.Order(), seen.Select(t => t.Id).Order());
        Assert.Equal(seen.Select(t => t.Date.Day).OrderDescending(), seen.Select(t => t.Date.Day));
        await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/transactions?page_token=nonsense").AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Filters_narrow_the_list()
    {
        using var home = await CreateAsync(fixture);
        var mine = await home.AddAsync();
        var joint = await home.AddAsync(home.NewJointAccount());
        var category = await home.AddCategoryAsync();
        var a = await home.SpendAsync(mine, Day(2026, 2, 1), -1, "100%  Juice_bar", category.Id);
        var b = await home.SpendAsync(joint, Day(2026, 2, 2), -2, "Juice bar");
        var c = await home.SpendAsync(joint, Day(2026, 2, 3), -3, "Rent");

        async Task<string[]> ListAsync(string query) =>
            [.. (await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?person_id={home.Alex.Id}&{query}")).Transactions.Select(t => t.Id)];

        Assert.Equal([c.Id, b.Id, a.Id], await ListAsync(""));
        Assert.Equal([c.Id, b.Id], (await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?person_id={home.Sam.Id}")).Transactions.Select(t => t.Id));
        Assert.Equal([a.Id], await ListAsync($"category_id={category.Id}"));
        Assert.Equal([c.Id, b.Id], await ListAsync("uncategorised=true"));
        Assert.Equal([b.Id], await ListAsync("from.year=2026&from.month=2&from.day=2&to.year=2026&to.month=2&to.day=2"));
        Assert.Equal([b.Id, a.Id], await ListAsync("text=juice"));
        Assert.Equal([a.Id], await ListAsync($"text={Uri.EscapeDataString("100% juice_")}"));
        Assert.Empty(await ListAsync($"text={Uri.EscapeDataString("juice%bar")}"));
    }

    [Fact]
    public async Task Counts_are_of_every_page_and_of_the_filters()
    {
        using var home = await CreateAsync(fixture);
        var (account, category) = (await home.AddAsync(), await home.AddCategoryAsync());
        for (var i = 0; i < 52; i++) await home.SpendAsync(account, Day(2026, 2, 1), -1 - i, i < 51 ? "Counted shop" : "Other");
        await home.SpendAsync(account, Day(2026, 2, 1), -100, "Counted shop", category.Id);
        async Task<(int, int, int)> CountAsync(string more)
        {
            var found = await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}{more}");
            return (found.Transactions.Count, found.TotalCount, found.UncategorisedCount);
        }

        Assert.Equal((50, 53, 52), await CountAsync(""));
        var next = (await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}")).NextPageToken;
        Assert.Equal((3, 53, 52), await CountAsync("&page_token=" + next));
        Assert.Equal((1, 1, 52), await CountAsync("&category_id=" + category.Id));
        Assert.Equal((50, 51, 51), await CountAsync("&uncategorised=true&rule_text=counted%20%20SHOP"));
        await home.CloseAsync(await ZeroAsync());
        Assert.Equal((50, 54, 53), await CountAsync(""));
        Assert.Equal((0, 0, 0), await CountAsync("&rule_text=counted"));

        // An account closes only at zero.
        async Task<Account> ZeroAsync()
        {
            await home.SpendAsync(account, Day(2026, 2, 1), -(await home.AccountAsync(account.Id)).BalanceCents, "Counted shop");
            return await home.AccountAsync(account.Id);
        }
    }

    [Fact]
    public async Task One_transaction_is_found_by_its_id()
    {
        using var home = await CreateAsync(fixture);
        var row = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -100);

        Assert.Equal(row, await home.GetAsync<Transaction>($"/prospera/v1/transactions/{row.Id}"));
        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/transactions/{Guid.NewGuid()}").AssertRefusedAsync(StatusCode.NotFound);
        await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/transactions/x").AssertRefusedAsync(StatusCode.InvalidArgument);
    }
}
