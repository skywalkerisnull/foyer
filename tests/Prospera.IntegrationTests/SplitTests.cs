using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Transactions;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Transactions split between categories.</summary>
[Collection(ProsperaCollection.Name)]
public class SplitTests(ProsperaFixture fixture)
{
    private static SplitPart Part(long cents, Category category, string note = "") => new() { AmountCents = cents, CategoryId = category.Id, Note = note };

    private static SplitTransactionRequest Request(Transaction row, params SplitPart[] parts) => new() { Version = row.Version, Parts = { parts } };

    private static Task<Transaction> SplitAsync(Household home, Transaction row, params SplitPart[] parts) =>
        home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:split", Request(row, parts));

    private static Task<HttpResponseMessage> SplitRawAsync(Household home, Transaction row, params SplitPart[] parts) =>
        home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:split", Request(row, parts));

    private static async Task AssertWrongAsync(string field, Task<HttpResponseMessage> call) =>
        Assert.Contains($"\"{field}\"", (await call.AssertRefusedAsync(StatusCode.InvalidArgument)).ToString());

    private async Task<(Household Home, Account Account, Category Food, Category House)> SetUpAsync()
    {
        var home = await CreateAsync(fixture);
        return (home, await home.AddAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync());
    }

    [Fact]
    public async Task Parts_must_total_the_amount()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -18450);

        await AssertWrongAsync("parts", SplitRawAsync(home, row, Part(-12000, food), Part(-6400, house)));
        await AssertWrongAsync("parts", SplitRawAsync(home, row, Part(-18450, food)));

        Assert.Equal(row, await home.ReadAsync(row));
        var split = await SplitAsync(home, row, Part(-12000, food), Part(-6450, house, "Paint"));
        Assert.Equal([Part(-12000, food), Part(-6450, house, "Paint")], split.Parts);
        Assert.Equal(split, await home.GetAsync<Transaction>($"/prospera/v1/transactions/{row.Id}"));
        // Another split takes its place, and an older copy is refused.
        await SplitAsync(home, split, Part(-1, food), Part(-9449, house), Part(-9000, food));
        await SplitRawAsync(home, split, Part(-450, food), Part(-18000, house)).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Equal(3, (await home.ReadAsync(row)).Parts.Count);
    }

    [Fact]
    public async Task Parts_must_share_the_sign()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -1000);

        await AssertWrongAsync("parts[1].amount_cents", SplitRawAsync(home, row, Part(-1500, food), Part(500, house)));
        await AssertWrongAsync("parts[1].amount_cents", SplitRawAsync(home, row, Part(-1000, food), Part(0, house)));
        await AssertWrongAsync("parts[1].category_id", SplitRawAsync(home, row, Part(-500, food), new SplitPart { AmountCents = -500 }));
    }

    [Fact]
    public async Task Transfer_cannot_be_split()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var cents = 83_000_000 + Random.Shared.Next(1_000_000);
        var paid = await home.SpendAsync(account, Day(2026, 2, 1), -cents);
        var received = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), cents);
        var link = new LinkTransferRequest { OutId = paid.Id, InId = received.Id };
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", link);
        await SplitRawAsync(home, await home.ReadAsync(paid), Part(-1, food), Part(1 - cents, house)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{paid.Id}:unlinkTransfer", new UnlinkTransferRequest());

        // Nor can a split one become a transfer, so it isn't offered as one.
        await SplitAsync(home, await home.ReadAsync(paid), Part(-1, food), Part(1 - cents, house));
        await home.PostRawAsync("/prospera/v1/transfers", link).AssertRefusedAsync(StatusCode.FailedPrecondition);
        var super = await home.AddAsync(AccountKind.Super);
        await home.PostRawAsync($"/prospera/v1/transactions/{paid.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = super.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.DoesNotContain((await home.GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest")).Suggestions, s => s.Outgoing.Id == paid.Id);
        Assert.Empty((await home.GetAsync<ListOtherHalvesResponse>($"/prospera/v1/transactions/{received.Id}/otherHalves")).Transactions);
    }

    [Fact]
    public async Task Split_counts_each_part_in_its_envelope()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var row = await SplitAsync(home, await home.SpendAsync(account, Day(2026, 2, 1), -1000), Part(-700, food), Part(-300, house));
        var whole = await home.SpendAsync(account, Day(2026, 2, 2), -50, categoryId: food.Id);
        await home.SpendAsync(account, Day(2026, 2, 3), 25);

        // What the budget reads.
        var id = Guid.Parse(account.Id);
        var lines = await fixture.WithDatabaseAsync(db => CategoryLines.Query(db).Where(l => l.AccountId == id).OrderBy(l => l.Date).ThenBy(l => l.Part)
            .ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal([(1, -700, food.Id), (2, -300, house.Id), (0, -50, food.Id), (0, 25, null)],
            lines.Select(l => (l.Part, l.AmountCents, l.CategoryId?.ToString())));
        Assert.Equal([row.Id, row.Id, whole.Id], lines.Take(3).Select(l => l.TransactionId.ToString()));
    }

    [Fact]
    public async Task Split_shows_in_money_in_and_out_by_category()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        await SplitAsync(home, await home.SpendAsync(account, Day(2026, 2, 1), -1000), Part(-600, food), Part(-300, house), Part(-100, food));
        await home.SpendAsync(account, Day(2026, 2, 2), -50, categoryId: food.Id);

        var month = await home.GetAsync<GetMoneyInOutResponse>($"/prospera/v1/money-in-out?year=2026&month=2&person_id={home.Alex.Id}");

        Assert.Equal([(food.Id, -750), (house.Id, -300)], month.Spending.Select(c => (c.CategoryId, c.AmountCents)));
        Assert.Equal((-1050, 0), (month.SpendingCents, month.UncategorisedOutCents));
        var found = await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}&category_id={food.Id}");
        Assert.Equal((2, 2), (found.TotalCount, found.Transactions.Count));
    }

    [Fact]
    public async Task Split_is_not_uncategorised()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var row = await SplitAsync(home, await home.SpendAsync(account, Day(2026, 2, 1), -1000, categoryId: food.Id), Part(-600, food), Part(-400, house));

        Assert.Equal("", row.CategoryId);
        var found = await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}&uncategorised=true");
        Assert.Equal((0, 0), (found.TotalCount, found.UncategorisedCount));
        // Choosing one category, or another amount, would lose the parts without saying so.
        await home.PostRawAsync("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = food.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.Client.CallRawAsync(HttpMethod.Patch, $"/prospera/v1/transactions/{row.Id}", new UpdateTransactionRequest { Version = row.Version, AmountCents = -1 }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        // Its categories are in use.
        Assert.True((await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Id == house.Id).InUse);
        await home.DeleteRawAsync($"/prospera/v1/categories/{house.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Unsplit_leaves_no_category()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var row = await SplitAsync(home, await home.SpendAsync(account, Day(2026, 2, 1), -1000, categoryId: food.Id), Part(-600, food), Part(-400, house));

        var whole = await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:unsplit", new UnsplitTransactionRequest { Version = row.Version });

        Assert.Equal(("", 0), (whole.CategoryId, whole.Parts.Count));
        Assert.Equal(whole, await home.ReadAsync(row));
        await home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:unsplit", new UnsplitTransactionRequest { Version = row.Version }).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:unsplit", new UnsplitTransactionRequest { Version = whole.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Rules_leave_a_split_alone()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var text = Guid.NewGuid().ToString("N");
        var row = await SplitAsync(home, await home.SpendAsync(account, Day(2026, 2, 1), -1000, text), Part(-600, food), Part(-400, house));
        await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = text, CategoryId = food.Id });

        await home.PostAsync<ApplyRulesResponse>("/prospera/v1/rules:apply", new ApplyRulesRequest());

        Assert.Equal(row, await home.ReadAsync(row));
    }

    [Fact]
    public async Task Undoing_the_import_removes_its_splits()
    {
        var (home, account, food, house) = await SetUpAsync();
        using var _ = home;
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
        {
            AccountId = account.Id, FileName = "bank.csv", Content = Google.Protobuf.ByteString.CopyFromUtf8("01/02/2026,-10.00,Shop\n"),
        });
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        var row = Assert.Single(await home.TransactionsAsync(account));
        await SplitAsync(home, row, Part(-600, food), Part(-400, house));

        Assert.Equal(1, Assert.Single((await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports).CategorisedCount);

        await home.RemoveImportAsync(draft);

        Assert.Empty(await home.TransactionsAsync(account));
        var id = Guid.Parse(row.Id);
        Assert.False(await fixture.WithDatabaseAsync(db => db.TransactionSplits.AnyAsync(s => s.TransactionId == id, TestContext.Current.CancellationToken)));
    }
}
