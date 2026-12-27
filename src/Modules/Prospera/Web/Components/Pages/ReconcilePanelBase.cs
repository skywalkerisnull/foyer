using Microsoft.AspNetCore.Components;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web.Components.Pages;

/// <summary>What each panel of an account's reconciling has: the account and where its reconciling stands.</summary>
public abstract class ReconcilePanelBase : AccountPanelBase
{
    protected AccountReconciliation View { get; private set; } = new();
    protected string Back => $"{Page}/reconcile";

    /// <summary>The statement under way.</summary>
    protected Reconciliation Open => View.Open!;

    /// <summary>Whether it is about the statement under way, which must then be there.</summary>
    protected virtual bool NeedsOpen => true;

    protected override async Task LoadAsync(Account account, CancellationToken ct)
    {
        if (account.Source != BalanceSource.Transactions || account.ClosedOn is not null) throw new ApiNotFoundException();
        View = await Api.GetReconciliationAsync(account.Id, 0, ct);
        if (NeedsOpen == View.Open is null) throw new ApiNotFoundException();
    }
}
