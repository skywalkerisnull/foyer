using System.Net;
using Prospera.Contracts.V1;

namespace Prospera.DemoData;

/// <summary>
/// Stage 7: the joint account reconciled to the month before last, and last month's statement half done, out by one ticked
/// transaction that the hints find. Nothing is added when anything has been reconciled already.
/// </summary>
internal sealed class ReconcileStage(Ready ready, TextWriter output)
{
    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server can reconcile yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<ListReconcileAccountsResponse>("/prospera/v1/reconciliations", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <returns>Nothing: what was ticked is what there is.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var accounts = (await api.GetAsync<ListReconcileAccountsResponse>("/prospera/v1/reconciliations", ct)).Accounts;
        if (accounts.Any(a => a.ReconciledTo is not null || a.OpenStatementDate is not null)) return [];
        // The joint account is always found, so nothing more is asked for.
        var account = (await HouseholdAccounts.FindAsync(api, [], ct)).Accounts[AccountKey.Joint];
        var thisMonth = new DateOnly(ready.Today.Year, ready.Today.Month, 1);
        var (finished, underWay) = (thisMonth.AddMonths(-1).AddDays(-1), thisMonth.AddDays(-1));
        var opened = new DateOnly(account.OpeningDate.Year, account.OpeningDate.Month, account.OpeningDate.Day);
        if (opened > finished) return [];

        Current = "reconciling a statement";
        var first = await TickAllAsync(account.Id, finished, ct);
        await SetClosingAsync(account.Id, first, finished, first.TickedCents, ct);
        var matching = (await ReadAsync(account.Id, ct)).Open;
        await api.PostAsync<FinishReconciliationResponse>($"/prospera/v1/reconciliations/{matching.Id}:finish", new FinishReconciliationRequest { Version = matching.Version }, ct);
        done.Add($"{account.Name} to {finished:yyyy-MM-dd}");

        Current = "starting the next statement";
        var second = await TickAllAsync(account.Id, underWay, ct);
        var view = await ReadAsync(account.Id, ct);
        if (view.LineCount > view.PageSize) view = await api.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation?page={(view.LineCount - 1) / view.PageSize + 1}", ct);
        // The latest whose amount no other line shares, so that it is the only one the hint can mean.
        var odd = view.Lines.Reverse().FirstOrDefault(l => view.Lines.Count(o => Math.Abs(o.AmountCents) == Math.Abs(l.AmountCents)) == 1);
        await SetClosingAsync(account.Id, second, underWay, second.TickedCents - (odd?.AmountCents ?? 0), ct);
        output.WriteLine($"  {account.Name} is reconciled to {finished:d MMM yyyy}, and last month's statement is waiting on the reconcile page");
        return [];
    }

    private Task<AccountReconciliation> ReadAsync(string account, CancellationToken ct) =>
        api.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{account}/reconciliation", ct);

    private async Task<Reconciliation> TickAllAsync(string account, DateOnly date, CancellationToken ct)
    {
        var started = await api.PostAsync<Reconciliation>($"/prospera/v1/accounts/{account}/reconciliation",
            new StartReconciliationRequest { AccountId = account, StatementDate = HistoryStage.ToDate(date) }, ct);
        await api.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{started.Id}:tick", new TickTransactionsRequest { All = true, Ticked = true }, ct);
        return (await ReadAsync(account, ct)).Open;
    }

    private async Task SetClosingAsync(string account, Reconciliation open, DateOnly date, long cents, CancellationToken ct) =>
        await api.PutAsync<Reconciliation>($"/prospera/v1/reconciliations/{open.Id}",
            new UpdateReconciliationRequest { Version = (await ReadAsync(account, ct)).Open.Version, StatementDate = HistoryStage.ToDate(date), ClosingCents = cents }, ct);
}
