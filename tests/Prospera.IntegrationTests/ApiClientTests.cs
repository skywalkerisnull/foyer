using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>The pages' client reaches each route, with its parameters where the route reads them.</summary>
[Collection(ProsperaCollection.Name)]
public class ApiClientTests(ProsperaFixture fixture)
{
    [Fact]
    public async Task Accounts_values_and_changes()
    {
        using var home = await CreateAsync(fixture);
        var api = new ProsperaApiClient(home.Client);
        var ct = TestContext.Current.CancellationToken;

        var account = await api.CreateAccountAsync(home.NewAccount(AccountKind.Super), ct);
        Assert.Equal(account, await api.GetAccountAsync(account.Id, ct));
        var edit = Edit(account);
        edit.Name = "Renamed";
        account = await api.UpdateAccountAsync(edit, ct);
        await api.RecordValueAsync(new RecordValueRequest { AccountId = account.Id, Date = Day(2026, 2, 1), AmountCents = 5 }, ct);
        Assert.Single(await api.ListValuesAsync(account.Id, ct));
        await api.DeleteValueAsync(new DeleteValueRequest { AccountId = account.Id, Date = Day(2026, 2, 1) }, ct);
        Assert.Empty(await api.ListValuesAsync(account.Id, ct));
        account = await api.CloseAccountAsync(new CloseAccountRequest { Id = account.Id, Version = account.Version }, ct);
        Assert.DoesNotContain(await api.ListAccountsAsync(ct: ct), a => a.Id == account.Id);
        Assert.Contains(await api.ListAccountsAsync(includeClosed: true, ct), a => a.Id == account.Id);
        account = await api.ReopenAccountAsync(new ReopenAccountRequest { Id = account.Id, Version = account.Version }, ct);
        await api.DeleteAccountAsync(account.Id, ct);

        var changes = await api.ListChangesAsync(new ListChangesRequest { RecordId = account.Id }, ct);
        Assert.Equal(["deleted", "reopened", "closed", "value_deleted", "value_recorded", "changed", "created"], changes.Changes.Select(c => c.Action));
    }

    [Fact]
    public async Task Transactions_transfers_and_net_worth()
    {
        using var home = await CreateAsync(fixture);
        var api = new ProsperaApiClient(home.Client);
        var ct = TestContext.Current.CancellationToken;
        var (from, to, fund) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync(AccountKind.Super));
        var category = await home.AddCategoryAsync();
        Task<Transaction> AddAsync(Account account, long cents) => api.CreateTransactionAsync(
            new CreateTransactionRequest { AccountId = account.Id, Date = Day(2026, 2, 1), AmountCents = cents, Description = "A & B" }, ct);

        var paid = await AddAsync(from, -8_123_123);
        var received = await AddAsync(to, 8_123_123);
        Assert.Contains(await api.ListTransferSuggestionsAsync(ct), s => s.Outgoing.Id == paid.Id && s.Incoming.Id == received.Id);
        Assert.Equal(received, Assert.Single(await api.ListOtherHalvesAsync(paid.Id, ct)));
        await api.LinkTransferAsync(new LinkTransferRequest { OutId = paid.Id, InId = received.Id }, ct);
        Assert.Equal(received.Id, (await api.GetTransactionAsync(paid.Id, ct)).TransferTransactionId);
        Assert.True((await api.ListTransfersAsync(new ListTransfersRequest(), ct)).TotalCount >= 1);
        paid = await api.UnlinkTransferAsync(paid.Id, ct);
        Assert.True(await api.LinkUnambiguousTransfersAsync(ct) >= 1);
        await api.UnlinkTransferAsync(paid.Id, ct);
        await api.MarkTransferToAccountAsync(new MarkTransferToAccountRequest { TransactionId = paid.Id, AccountId = fund.Id }, ct);
        paid = await api.UnlinkTransferAsync(paid.Id, ct);
        paid = await api.UpdateTransactionAsync(new UpdateTransactionRequest { Id = paid.Id, Version = paid.Version, Note = "n" }, ct);
        Assert.Equal(1, await api.CategoriseTransactionsAsync(new CategoriseTransactionsRequest { Ids = { paid.Id }, CategoryId = category.Id }, ct));

        var found = await api.ListTransactionsAsync(new ListTransactionsRequest
        {
            PersonId = home.Alex.Id, AccountId = from.Id, CategoryId = category.Id, From = Day(2026, 2, 1), To = Day(2026, 2, 1), Text = "a & b", RuleText = "A  &",
        }, ct);
        Assert.Equal(paid.Id, Assert.Single(found.Transactions).Id);
        Assert.Equal(-8_123_123, (await api.GetMoneyInOutAsync(2026, 2, home.Alex.Id, ct)).SpendingCents);
        Assert.Contains((await api.GetNetWorthAsync(ct)).People, p => p.PersonId == home.Alex.Id);
        Assert.True((await api.GetNetWorthHistoryAsync(HistoryRange.All, ct)).Count >= 1);
        paid = await api.GetTransactionAsync(paid.Id, ct);
        SplitPart Part(long cents) => new() { AmountCents = cents, CategoryId = category.Id };
        paid = await api.SplitTransactionAsync(new SplitTransactionRequest { Id = paid.Id, Version = paid.Version, Parts = { Part(-8_000_000), Part(-123_123) } }, ct);
        Assert.Equal(2, paid.Parts.Count);
        paid = await api.UnsplitTransactionAsync(new UnsplitTransactionRequest { Id = paid.Id, Version = paid.Version }, ct);
        Assert.Empty(paid.Parts);
        await api.DeleteTransactionAsync(paid.Id, ct);
    }

    [Fact]
    public async Task Imports()
    {
        using var home = await CreateAsync(fixture);
        var api = new ProsperaApiClient(home.Client);
        var ct = TestContext.Current.CancellationToken;
        var account = await home.AddAsync();
        var file = new StartImportRequest { AccountId = account.Id, FileName = "a.csv", Content = Google.Protobuf.ByteString.CopyFromUtf8("01/02/2026,-1.00,Shop\n") };

        await api.DiscardImportAsync((await api.StartImportAsync(file, ct)).Id, ct);
        var draft = await api.StartImportAsync(file, ct);
        var preview = await api.GetImportPreviewAsync(draft.Id, ct);
        preview = await api.SetCsvMappingAsync(new SetCsvMappingRequest { Id = draft.Id, Version = preview.Import.Version, Mapping = preview.Mapping }, ct);
        var done = await api.ConfirmImportAsync(new ConfirmImportRequest { Id = draft.Id, Version = preview.Import.Version }, ct);
        Assert.Equal(done, Assert.Single(await api.ListImportsAsync(account.Id, ct)));
        Assert.Equal(ImportState.Undone, (await api.UndoImportAsync(done.Id, (await api.GetImportAsync(done.Id, ct)).PlanToken, ct: ct)).State);
    }

    [Fact]
    public async Task Categories_and_rules()
    {
        using var home = await CreateAsync(fixture);
        var api = new ProsperaApiClient(home.Client);
        var ct = TestContext.Current.CancellationToken;

        var category = await api.CreateCategoryAsync(new CreateCategoryRequest { Name = Guid.NewGuid().ToString("N"), Group = "Test", Kind = CategoryKind.Income }, ct);
        category = await api.UpdateCategoryAsync(new UpdateCategoryRequest { Id = category.Id, Version = category.Version, Name = category.Name, Group = "Other", Kind = category.Kind }, ct);
        category = await api.ArchiveCategoryAsync(new ArchiveCategoryRequest { Id = category.Id, Version = category.Version }, ct);
        Assert.Contains(category, await api.ListCategoriesAsync(includeArchived: true, ct));
        category = await api.RestoreCategoryAsync(new RestoreCategoryRequest { Id = category.Id, Version = category.Version }, ct);
        var rule = await api.CreateRuleAsync(new CreateRuleRequest { Text = Guid.NewGuid().ToString(), CategoryId = category.Id }, ct);
        rule = await api.UpdateRuleAsync(new UpdateRuleRequest { Id = rule.Id, Version = rule.Version, Text = Guid.NewGuid().ToString(), CategoryId = category.Id }, ct);
        Assert.Contains(await api.MoveRuleAsync(new MoveRuleRequest { Id = rule.Id }, ct), r => r.Id == rule.Id);
        Assert.True(await api.ApplyRulesAsync(ct) >= 0);
        await api.DeleteRuleAsync(rule.Id, ct);
        Assert.DoesNotContain(await api.ListRulesAsync(ct), r => r.Id == rule.Id);
        await api.DeleteCategoryAsync(category.Id, ct);
    }
}
