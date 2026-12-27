using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Taking an import out again, whatever has happened since.</summary>
[Collection(ProsperaCollection.Name)]
public class ImportRemovalTests(ProsperaFixture fixture)
{
    private const string Header = "Date,Amount,Description\n";
    private const string First = Header + "03/02/2026,-20.00,Invented Grocer\n04/02/2026,-5.00,Invented Coffee\n";
    private const string Overlap = Header + "04/02/2026,-5.00,Invented Coffee\n05/02/2026,-7.00,Invented Bakery\n";

    private static async Task<Import> ImportAsync(Household home, Account account, string text, string name)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = name, Content = ByteString.CopyFromUtf8(text) });
        return await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    private static Task<Import> RemoveAsync(Household home, Import import, bool shared = false, bool reopen = false) =>
        home.RemoveImportAsync(import, shared, reopen);

    private static Task<GetImportResponse> ReadAsync(Household home, Import import) => home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}");

    private static async Task<long[]> AmountsAsync(Household home, Account account) =>
        [.. (await home.TransactionsAsync(account)).Select(t => t.AmountCents).Order()];

    [Fact]
    public async Task What_a_later_file_also_has_stays_as_that_files()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var first = await ImportAsync(home, account, First, "first.csv");
        var later = await ImportAsync(home, account, Overlap, "later.csv");

        var before = await ReadAsync(home, first);
        Assert.Equal((1, 1, 2, 0), (before.Keeping.Removed, before.Keeping.Kept, before.RemovingAll.Removed, before.RemovingAll.Kept));
        Assert.Equal((-32_00, -12_00), (before.Keeping.BalanceBeforeCents, before.Keeping.BalanceAfterCents));
        Assert.Equal(("later.csv", 1), (before.Keeping.SharedWith.Single().FileName, before.Keeping.SharedWith.Single().Count));

        var removed = await RemoveAsync(home, first);

        Assert.Equal((ImportState.Undone, 1, 1), (removed.State, removed.RemovedCount, removed.KeptCount));
        Assert.Equal(home.Alex.Id, removed.RemovedBy);
        Assert.Equal(new long[] { -7_00, -5_00 }, await AmountsAsync(home, account));
        Assert.Equal(2, (await ReadAsync(home, later)).Import.TransactionCount);

        await RemoveAsync(home, later);
        Assert.Empty(await home.TransactionsAsync(account));
        // And the first file comes in whole again.
        Assert.Equal(2, (await ImportAsync(home, account, First, "first.csv")).Result.Saved);
    }

    [Fact]
    public async Task The_later_file_can_be_removed_first_and_shared_ones_too()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var first = await ImportAsync(home, account, First, "first.csv");
        var later = await ImportAsync(home, account, Overlap, "later.csv");

        await RemoveAsync(home, later);
        Assert.Equal(new long[] { -20_00, -5_00 }, await AmountsAsync(home, account));

        await ImportAsync(home, account, Overlap, "later.csv");
        await RemoveAsync(home, first, shared: true);
        Assert.Equal(new long[] { -7_00 }, await AmountsAsync(home, account));
    }

    [Fact]
    public async Task Sorted_split_noted_and_linked_rows_go_and_the_other_side_stays_a_transfer()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var old = await ImportAsync(home, account, First + "06/02/2026,-100.00,To savings\n", "old.csv");
        await ImportAsync(home, account, Header + "10/03/2026,-9.00,Newer\n", "newer.csv");
        var rows = await home.TransactionsAsync(account);
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise",
            new CategoriseTransactionsRequest { Ids = { rows.Single(r => r.AmountCents == -20_00).Id }, CategoryId = category.Id });
        var savings = await home.AddAsync(AccountKind.Savings);
        var received = await home.SpendAsync(savings, Day(2026, 2, 6), 100_00);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = rows.Single(r => r.AmountCents == -100_00).Id, InId = received.Id });

        var keeping = (await ReadAsync(home, old)).Keeping;
        Assert.Equal((3, 1, 1), (keeping.Removed, keeping.Categorised, keeping.Linked));
        await RemoveAsync(home, old);

        Assert.Equal(new long[] { -9_00 }, await AmountsAsync(home, account));
        // It counts as it did: still a transfer from this account, whose side of it is gone.
        var left = await home.ReadAsync(received);
        Assert.Equal((account.Id, ""), (left.TransferAccountId, left.TransferTransactionId));
    }

    [Fact]
    public async Task A_closed_account_has_to_be_reopened_when_it_would_be_left_with_a_balance()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 25_00);
        var done = await ImportAsync(home, account, First, "first.csv");
        await home.CloseAsync(await home.AccountAsync(account.Id));

        Assert.True((await ReadAsync(home, done)).Keeping.NeedsReopen);
        await home.PostRawAsync($"/prospera/v1/imports/{done.Id}:undo", await home.RemovalAsync(done)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await RemoveAsync(home, done, reopen: true);

        var after = await home.AccountAsync(account.Id);
        Assert.Equal((null, 25_00L), (after.ClosedOn, after.BalanceCents));
    }

    [Fact]
    public async Task A_closed_account_whose_balance_stays_zero_stays_closed()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var done = await ImportAsync(home, account, Header + "03/02/2026,-20.00,Out\n04/02/2026,20.00,Back\n", "nothing.csv");
        await home.CloseAsync(await home.AccountAsync(account.Id));

        await RemoveAsync(home, done);

        Assert.NotNull((await home.AccountAsync(account.Id)).ClosedOn);
        Assert.Empty(await home.TransactionsAsync(account));
    }

    [Fact]
    public async Task Two_people_removing_at_once_remove_it_once()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var first = await ImportAsync(home, account, First, "first.csv");
        var later = await ImportAsync(home, account, Overlap, "later.csv");

        var (removal, other) = (await home.RemovalAsync(first), await home.RemovalAsync(later));
        Task<HttpResponseMessage> RawAsync(Import import, UndoImportRequest request) => home.PostRawAsync($"/prospera/v1/imports/{import.Id}:undo", request);

        var answers = await Task.WhenAll(RawAsync(first, removal), RawAsync(first, removal), RawAsync(later, other));

        // The first to be let in is done. What was seen before it for the other import no longer holds.
        Assert.All(answers, a => Assert.True(a.IsSuccessStatusCode || a.StatusCode == HttpStatusCode.Conflict, a.StatusCode.ToString()));
        Assert.Equal(answers[0].IsSuccessStatusCode, answers[1].IsSuccessStatusCode);
        Assert.NotEqual(answers[0].IsSuccessStatusCode, answers[2].IsSuccessStatusCode);
        Assert.Single([.. await home.ChangesAsync(first.Id), .. await home.ChangesAsync(later.Id)], c => c.Action == "undone");
    }

    [Fact]
    public async Task The_same_rows_in_twice_under_other_words_are_marked()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        const string rows = "03/02/2026,-20.00,{0} one\n04/02/2026,-5.00,{0} two\n05/02/2026,-7.00,{0} three\n";
        var first = await ImportAsync(home, account, Header + string.Format(System.Globalization.CultureInfo.InvariantCulture, rows, "Plain"), "plain.csv");
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
        {
            AccountId = account.Id, FileName = "tidied.csv", Content = ByteString.CopyFromUtf8(Header + string.Format(System.Globalization.CultureInfo.InvariantCulture, rows, "Tidied")),
        });
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
        var second = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm",
            new ConfirmImportRequest { Version = draft.Version, IncludeLines = { preview.Rows.Select(r => r.Line) } });

        var listed = (await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports.ToDictionary(i => i.Id);

        Assert.Equal((first.Id, 3), (listed[second.Id].MayRepeatImportId, listed[second.Id].RepeatCount));
        Assert.Equal("", listed[first.Id].MayRepeatImportId);
        Assert.All((await ReadAsync(home, second)).Transactions, t => Assert.Equal(first.Id, t.SimilarImportId));
    }
}
