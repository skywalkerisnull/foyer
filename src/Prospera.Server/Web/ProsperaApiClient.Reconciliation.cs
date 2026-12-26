using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

public sealed partial class ProsperaApiClient
{
    public async Task<IReadOnlyList<ReconcileAccount>> ListReconcileAccountsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListReconcileAccountsResponse>(HttpMethod.Get, "v1/reconciliations", null, ct)).Accounts;

    public Task<AccountReconciliation> GetReconciliationAsync(string accountId, int page = 0, CancellationToken ct = default) =>
        SendAsync<AccountReconciliation>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/reconciliation{Query(("page", page > 0 ? Number(page) : ""))}", null, ct);

    public Task<Reconciliation> StartReconciliationAsync(StartReconciliationRequest request, CancellationToken ct = default) =>
        SendAsync<Reconciliation>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/reconciliation", request, ct);

    public Task<Reconciliation> UpdateReconciliationAsync(UpdateReconciliationRequest request, CancellationToken ct = default) =>
        SendAsync<Reconciliation>(HttpMethod.Put, $"v1/reconciliations/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task TickTransactionsAsync(TickTransactionsRequest request, CancellationToken ct = default) =>
        SendAsync<TickTransactionsResponse>(HttpMethod.Post, $"v1/reconciliations/{Uri.EscapeDataString(request.Id)}:tick", request, ct);

    public Task AddToReconciliationAsync(AddToReconciliationRequest request, CancellationToken ct = default) =>
        SendAsync<AddToReconciliationResponse>(HttpMethod.Post, $"v1/reconciliations/{Uri.EscapeDataString(request.Id)}:add", request, ct);

    public Task FinishReconciliationAsync(FinishReconciliationRequest request, CancellationToken ct = default) =>
        SendAsync<FinishReconciliationResponse>(HttpMethod.Post, $"v1/reconciliations/{Uri.EscapeDataString(request.Id)}:finish", request, ct);

    public Task DiscardReconciliationAsync(DiscardReconciliationRequest request, CancellationToken ct = default) =>
        SendAsync<DiscardReconciliationResponse>(HttpMethod.Post, $"v1/reconciliations/{Uri.EscapeDataString(request.Id)}:discard", request, ct);

    public Task UndoReconciliationAsync(UndoReconciliationRequest request, CancellationToken ct = default) =>
        SendAsync<UndoReconciliationResponse>(HttpMethod.Post, $"v1/reconciliations/{Uri.EscapeDataString(request.Id)}:undo", request, ct);
}
