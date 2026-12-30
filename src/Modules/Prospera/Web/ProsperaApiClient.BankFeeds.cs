using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Bank feeds.</summary>
public sealed partial class ProsperaApiClient
{
    public async Task<IReadOnlyList<FeedProvider>> ListFeedProvidersAsync(CancellationToken ct = default) =>
        (await SendAsync<ListFeedProvidersResponse>(HttpMethod.Get, "v1/bank-feed-providers", null, ct)).Providers;

    /// <summary>Oldest first, with their banks and accounts.</summary>
    public async Task<IReadOnlyList<BankFeed>> ListBankFeedsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListBankFeedsResponse>(HttpMethod.Get, "v1/bank-feeds", null, ct)).Feeds;

    /// <summary>What banks have and haven't settled, for the accounts that have any.</summary>
    /// <param name="accountId">Only this account's; empty for every account's.</param>
    public async Task<IReadOnlyList<PendingAccount>> ListPendingPaymentsAsync(string accountId = "", CancellationToken ct = default) =>
        (await SendAsync<ListPendingPaymentsResponse>(HttpMethod.Get, "v1/pending-payments" + (accountId.Length == 0 ? "" : "?account_id=" + Uri.EscapeDataString(accountId)), null, ct)).Accounts;

    /// <summary>What was typed goes in the body only, and none of it comes back.</summary>
    public Task<BankFeed> CreateBankFeedAsync(CreateBankFeedRequest request, CancellationToken ct = default) =>
        SendAsync<BankFeed>(HttpMethod.Post, "v1/bank-feeds", request, ct);

    public Task<BankFeed> SetBankFeedKeyAsync(SetBankFeedKeyRequest request, CancellationToken ct = default) =>
        SendAsync<BankFeed>(HttpMethod.Post, $"v1/bank-feeds/{Uri.EscapeDataString(request.Id)}:setKey", request, ct);

    public Task<BankFeed> PauseBankFeedAsync(string id, bool isPaused, CancellationToken ct = default) =>
        SendAsync<BankFeed>(HttpMethod.Post, $"v1/bank-feeds/{Uri.EscapeDataString(id)}:pause", new PauseBankFeedRequest { Id = id, IsPaused = isPaused }, ct);

    public Task<BankFeed> FetchBankFeedAsync(string id, CancellationToken ct = default) =>
        SendAsync<BankFeed>(HttpMethod.Post, $"v1/bank-feeds/{Uri.EscapeDataString(id)}:fetch", new FetchBankFeedRequest { Id = id }, ct);

    public Task DeleteBankFeedAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteBankFeedResponse>(HttpMethod.Delete, $"v1/bank-feeds/{Uri.EscapeDataString(id)}", null, ct);

    public Task<GetBankFeedAccountResponse> GetBankFeedAccountAsync(string id, CancellationToken ct = default) =>
        SendAsync<GetBankFeedAccountResponse>(HttpMethod.Get, $"v1/bank-feed-accounts/{Uri.EscapeDataString(id)}", null, ct);

    public Task<BankFeedAccount> MatchBankFeedAccountAsync(MatchBankFeedAccountRequest request, CancellationToken ct = default) =>
        SendAsync<BankFeedAccount>(HttpMethod.Post, $"v1/bank-feed-accounts/{Uri.EscapeDataString(request.Id)}:match", request, ct);

    public Task<BankFeedAccount> AnswerBankFeedSignsAsync(AnswerBankFeedSignsRequest request, CancellationToken ct = default) =>
        SendAsync<BankFeedAccount>(HttpMethod.Post, $"v1/bank-feed-accounts/{Uri.EscapeDataString(request.Id)}:answerSigns", request, ct);

    public Task<BankFeedAccount> RestartBankFeedAccountAsync(string id, CancellationToken ct = default) =>
        SendAsync<BankFeedAccount>(HttpMethod.Post, $"v1/bank-feed-accounts/{Uri.EscapeDataString(id)}:restart", new RestartBankFeedAccountRequest { Id = id }, ct);

    public Task SeparateBankFeedPaymentAsync(SeparateBankFeedPaymentRequest request, CancellationToken ct = default) =>
        SendAsync<SeparateBankFeedPaymentResponse>(HttpMethod.Post, $"v1/bank-feed-accounts/{Uri.EscapeDataString(request.AccountId)}:separate", request, ct);

    public Task BringBackLeftOutAsync(BringBackLeftOutRequest request, CancellationToken ct = default) =>
        SendAsync<BringBackLeftOutResponse>(HttpMethod.Post, $"v1/bank-feed-accounts/{Uri.EscapeDataString(request.AccountId)}:bringBack", request, ct);
}
