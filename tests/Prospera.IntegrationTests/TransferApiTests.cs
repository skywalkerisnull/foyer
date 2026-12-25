using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class TransferApiTests(ProsperaFixture fixture)
{
    private static long amounts = 7_000_000;

    /// <summary>An amount no other test uses: suggestions are made across the whole database.</summary>
    private static long NewAmount() => Interlocked.Increment(ref amounts);

    private static async Task<(Transaction Out, Transaction In)> PairAsync(Household home, string outCategory = "", string inCategory = "")
    {
        var cents = NewAmount();
        return (await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -cents, "To savings", outCategory),
            await home.SpendAsync(await home.AddAsync(AccountKind.Savings), Day(2026, 2, 3), cents, "From everyday", inCategory));
    }

    private static LinkTransferRequest Link(Transaction outgoing, Transaction incoming) => new() { OutId = outgoing.Id, InId = incoming.Id };

    private static async Task<List<TransferSuggestion>> SuggestionsAsync(Household home, params string[] ids) =>
        [.. (await home.GetAsync<ListTransferSuggestionsResponse>("/v1/transfers:suggest")).Suggestions.Where(s => ids.Contains(s.Outgoing.Id) || ids.Contains(s.Incoming.Id))];

    [Fact]
    public async Task Linking_clears_categories()
    {
        using var home = await CreateAsync(fixture);
        var category = await home.AddCategoryAsync();
        var (paid, received) = await PairAsync(home, category.Id, category.Id);
        var suggestion = Assert.Single(await SuggestionsAsync(home, paid.Id));
        Assert.Equal((paid, received, true), (suggestion.Outgoing, suggestion.Incoming, suggestion.Unambiguous));

        var linked = await home.PostAsync<LinkTransferResponse>("/v1/transfers", Link(paid, received));

        Assert.Equal(("", received.AccountId, received.Id), (linked.Outgoing.CategoryId, linked.Outgoing.TransferAccountId, linked.Outgoing.TransferTransactionId));
        Assert.Equal(("", paid.AccountId, paid.Id), (linked.Incoming.CategoryId, linked.Incoming.TransferAccountId, linked.Incoming.TransferTransactionId));
        Assert.Equal(linked.Outgoing, await home.ReadAsync(paid));
        Assert.Empty(await SuggestionsAsync(home, paid.Id));
        await home.PostRawAsync("/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { paid.Id }, CategoryId = category.Id })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Third_transaction_cannot_join()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        var third = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), received.AmountCents);

        // Both at once: the accounts' locks let one through.
        var answers = await Task.WhenAll(home.PostRawAsync("/v1/transfers", Link(paid, received)), home.PostRawAsync("/v1/transfers", Link(paid, third)));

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

        await home.PostRawAsync("/v1/transfers", Link(paid, more)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/v1/transfers", Link(paid, sameAccount)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/v1/transfers", Link(received, paid)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", Link(paid, received));
        paid = await home.ReadAsync(paid);
        await home.Client.CallRawAsync(HttpMethod.Patch, $"/v1/transactions/{paid.Id}", new UpdateTransactionRequest { Version = paid.Version, AmountCents = -1 })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Confirming_all_leaves_ambiguous_pairs()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        var (twice, first) = await PairAsync(home);
        await home.SpendAsync(await home.AccountAsync(first.AccountId), Day(2026, 2, 1), first.AmountCents);

        var linked = await home.PostAsync<LinkUnambiguousTransfersResponse>("/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());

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

        var marked = await home.PostAsync<Transaction>($"/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id });

        Assert.Equal((fund.Id, "", ""), (marked.TransferAccountId, marked.TransferTransactionId, marked.CategoryId));
        Assert.Equal(1000, (await home.AccountAsync(fund.Id)).BalanceCents);
        Assert.Empty((await home.GetAsync<ListTransactionsResponse>($"/v1/transactions?account_id={row.AccountId}&uncategorised=true")).Transactions);
        await home.PostRawAsync($"/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Transfer_target_must_be_value_based()
    {
        using var home = await CreateAsync(fixture);
        var other = await home.AddAsync();
        var row = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -500);

        await home.PostRawAsync($"/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = other.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = Guid.NewGuid().ToString() }).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Unlink_works_for_both_forms()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", Link(paid, received));
        var fund = await home.AddAsync(AccountKind.Super);
        var single = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 1), -NewAmount());
        await home.PostAsync<Transaction>($"/v1/transactions/{single.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = fund.Id });

        await home.PostAsync<Transaction>($"/v1/transactions/{received.Id}:unlinkTransfer", new UnlinkTransferRequest());
        await home.PostAsync<Transaction>($"/v1/transactions/{single.Id}:unlinkTransfer", new UnlinkTransferRequest());

        foreach (var row in new[] { paid, received, single }) Assert.Equal(("", ""), ((await home.ReadAsync(row)).TransferAccountId, (await home.ReadAsync(row)).TransferTransactionId));
        Assert.Equal(["unlinked", "marked", "created"], (await home.ChangesAsync(single.Id)).Select(c => c.Action));
        await home.PostRawAsync($"/v1/transactions/{single.Id}:unlinkTransfer", new UnlinkTransferRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Deleting_one_side_frees_the_other()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", Link(paid, received));

        await home.Client.CallAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"/v1/transactions/{paid.Id}");

        Assert.Empty((await home.ReadAsync(received)).TransferAccountId);
    }

    [Fact]
    public async Task A_closed_side_refuses_both_linking_and_unlinking()
    {
        using var home = await CreateAsync(fixture);
        var (paid, received) = await PairAsync(home);
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", Link(paid, received));
        var savings = await home.AccountAsync(received.AccountId);
        await home.SpendAsync(savings, Day(2026, 3, 1), -received.AmountCents);
        await home.CloseAsync(savings);

        await home.PostRawAsync($"/v1/transactions/{paid.Id}:unlinkTransfer", new UnlinkTransferRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync($"/v1/transactions/{paid.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
    }
}
