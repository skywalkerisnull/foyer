using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

public class TransferApiTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static long amounts = 7_000_000;

    /// <summary>An amount no other test uses, nor any near it: suggestions are made across the whole database.</summary>
    private static long NewAmount() => Interlocked.Add(ref amounts, 10);

    private static async Task<(Transaction Out, Transaction In)> PairAsync(Household home, string outCategory = "", string inCategory = "")
    {
        var cents = NewAmount();
        return (await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -cents, "To savings", outCategory),
            await home.SpendAsync(await home.AddAsync(AccountKind.Savings), Day(2026, 2, 3), cents, "From everyday", inCategory));
    }

    private static LinkTransferRequest Link(Transaction outgoing, Transaction incoming) => new() { OutId = outgoing.Id, InId = incoming.Id };

    private static async Task<List<TransferSuggestion>> SuggestionsAsync(Household home, params string[] ids) =>
        [.. (await home.GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest")).Suggestions.Where(s => ids.Contains(s.Outgoing.Id) || ids.Contains(s.Incoming.Id))];

    [Fact]
    public async Task Linking_clears_categories()
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();
        var (paid, received) = await PairAsync(home, category.Id, category.Id);
        var suggestion = Assert.Single(await SuggestionsAsync(home, paid.Id));
        Assert.Equal((paid, received, true), (suggestion.Outgoing, suggestion.Incoming, suggestion.Unambiguous));

        var linked = await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, received));

        Assert.Equal(("", received.AccountId, received.Id), (linked.Outgoing.CategoryId, linked.Outgoing.TransferAccountId, linked.Outgoing.TransferTransactionId));
        Assert.Equal(("", paid.AccountId, paid.Id), (linked.Incoming.CategoryId, linked.Incoming.TransferAccountId, linked.Incoming.TransferTransactionId));
        Assert.Equal(linked.Outgoing, await home.ReadAsync(paid));
        Assert.Empty(await SuggestionsAsync(home, paid.Id));
        await home.PostRawAsync("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { paid.Id }, CategoryId = category.Id })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Third_transaction_cannot_join()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        var third = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), received.AmountCents);

        // Both at once: the accounts' locks let one through.
        var answers = await Task.WhenAll(home.PostRawAsync("/prospera/v1/transfers", Link(paid, received)), home.PostRawAsync("/prospera/v1/transfers", Link(paid, third)));

        Assert.Single(answers, a => a.IsSuccessStatusCode);
        await Task.FromResult(answers.Single(a => !a.IsSuccessStatusCode)).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Unequal_amounts_are_refused()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        var more = await home.SpendAsync(await home.AccountAsync(received.AccountId), Day(2026, 2, 1), received.AmountCents + 1);
        var sameAccount = await home.SpendAsync(await home.AccountAsync(paid.AccountId), Day(2026, 2, 1), received.AmountCents);

        await home.PostRawAsync("/prospera/v1/transfers", Link(paid, more)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/prospera/v1/transfers", Link(paid, sameAccount)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/prospera/v1/transfers", Link(received, paid)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, received));
        paid = await home.ReadAsync(paid);
        await home.Client.CallRawAsync(HttpMethod.Patch, $"/prospera/v1/transactions/{paid.Id}", new UpdateTransactionRequest { Version = paid.Version, AmountCents = -1 })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Confirming_all_leaves_ambiguous_pairs()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        var (twice, first) = await PairAsync(home);
        await home.SpendAsync(await home.AccountAsync(first.AccountId), Day(2026, 2, 1), first.AmountCents);

        var linked = await home.PostAsync<LinkUnambiguousTransfersResponse>("/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());

        Assert.True(linked.Count >= 1);
        Assert.Equal(received.Id, (await home.ReadAsync(paid)).TransferTransactionId);
        Assert.Empty((await home.ReadAsync(twice)).TransferTransactionId);
        Assert.Equal(2, (await SuggestionsAsync(home, twice.Id)).Count(s => !s.Unambiguous));
    }

    [Fact]
    public async Task Transfer_to_value_account_leaves_its_value()
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();
        var fund = await home.AddAsync(AccountKind.Super);
        await home.RecordAsync(fund, Day(2026, 1, 31), 1000);
        var row = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -500, categoryId: category.Id);

        var marked = await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id });

        Assert.Equal((fund.Id, "", ""), (marked.TransferAccountId, marked.TransferTransactionId, marked.CategoryId));
        Assert.Equal(1000, (await home.AccountAsync(fund.Id)).BalanceCents);
        Assert.Empty((await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={row.AccountId}&uncategorised=true")).Transactions);
        await home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Transfer_target_is_another_account_that_exists()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var row = await home.SpendAsync(account, Day(2026, 2, 1), -500);

        await home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = account.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = Guid.NewGuid().ToString() }).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Unlink_works_for_both_forms()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, received));
        var fund = await home.AddAsync(AccountKind.Super);
        var single = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -NewAmount());
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{single.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id });

        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{received.Id}:unlinkTransfer", new UnlinkTransferRequest());
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{single.Id}:unlinkTransfer", new UnlinkTransferRequest());

        foreach (var row in new[] { paid, received, single }) Assert.Equal(("", ""), ((await home.ReadAsync(row)).TransferAccountId, (await home.ReadAsync(row)).TransferTransactionId));
        Assert.Equal(["unlinked", "marked", "created"], (await home.ChangesAsync(single.Id)).Select(c => c.Action));
        await home.PostRawAsync($"/prospera/v1/transactions/{single.Id}:unlinkTransfer", new UnlinkTransferRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Deleting_one_side_frees_the_other()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, received));

        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/prospera/v1/transactions/{paid.Id}");

        Assert.Empty((await home.ReadAsync(received)).TransferAccountId);
    }

    [Fact]
    public async Task A_closed_side_refuses_both_linking_and_unlinking()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, received));
        var savings = await home.AccountAsync(received.AccountId);
        await home.SpendAsync(savings, Day(2026, 3, 1), -received.AmountCents);
        await home.CloseAsync(savings);

        await home.PostRawAsync($"/prospera/v1/transactions/{paid.Id}:unlinkTransfer", new UnlinkTransferRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync($"/prospera/v1/transactions/{paid.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Other_halves_are_nearest_first_within_45_days_and_those_on_the_same_account_last()
    {
        using var home = await CreateAsync(fixture);
        var cents = NewAmount();
        var (from, to, closed) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync(opening: -cents));
        var paid = await home.SpendAsync(from, Day(2026, 3, 1), -cents);
        var far = await home.SpendAsync(to, Day(2026, 4, 15), cents);
        var near = await home.SpendAsync(to, Day(2026, 2, 20), cents);
        await home.SpendAsync(to, Day(2026, 4, 16), cents);
        await home.SpendAsync(to, Day(2026, 3, 1), -cents);
        await home.SpendAsync(to, Day(2026, 3, 1), cents + 1);
        // It may have gone straight through this account, on the very day even.
        var here = await home.SpendAsync(from, Day(2026, 3, 1), cents);
        await home.SpendAsync(closed, Day(2026, 3, 1), cents);
        await home.CloseAsync(await home.AccountAsync(closed.Id));
        var url = $"/prospera/v1/transactions/{paid.Id}/otherHalves";

        Assert.Equal([near, far, here], (await home.GetAsync<ListOtherHalvesResponse>(url)).Transactions);
        // Suggestions stay within three days.
        Assert.Empty(await SuggestionsAsync(home, near.Id, far.Id));
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, far));

        await home.Client.CallRawAsync(HttpMethod.Get, url).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Empty((await home.GetAsync<ListOtherHalvesResponse>($"/prospera/v1/transactions/{(await home.SpendAsync(from, Day(2026, 3, 2), -cents - 7)).Id}/otherHalves")).Transactions);
    }

    [Fact]
    public async Task Transfers_of_both_forms_are_listed_once_across_pages()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", Link(paid, received));
        var (account, super) = (await home.AddAsync(), await home.AddAsync(AccountKind.Super));
        var marked = new List<string>();
        for (var i = 0; i < 51; i++)
        {
            var row = await home.SpendAsync(account, Day(2026, 2, 1 + (i % 28)), i == 0 ? 5 : -5 - i);
            await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = super.Id });
            marked.Add(row.Id);
        }

        var all = new List<Transfer>();
        var token = "";
        do
        {
            var page = await home.GetAsync<ListTransfersResponse>($"/prospera/v1/transfers?page_token={token}");
            all.AddRange(page.Transfers);
            token = page.NextPageToken;
            Assert.True(page.Transfers.Count == 50 || token.Length == 0);
            if (token.Length == 0) Assert.Equal(all.Count, page.TotalCount);
        }
        while (token.Length > 0);

        var pair = Assert.Single(all, t => t.Outgoing?.Id == paid.Id);
        Assert.Equal((received.Id, received.AccountId), (pair.Incoming.Id, pair.Outgoing.TransferAccountId));
        Assert.Equal(marked.Order(), all.Where(t => t.Outgoing is null || t.Incoming is null).Select(t => (t.Outgoing ?? t.Incoming).Id).Where(marked.Contains).Order());
        Assert.Equal(super.Id, Assert.Single(all, t => t.Incoming?.Id == marked[0]).Incoming.TransferAccountId);
        var dates = all.Select(t => (t.Outgoing ?? t.Incoming).Date).Select(d => new DateOnly(d.Year, d.Month, d.Day)).ToList();
        Assert.Equal(dates.OrderDescending(), dates);
    }
}
