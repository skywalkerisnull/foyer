using Microsoft.AspNetCore.Components;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web.Components.Pages;

/// <summary>What each panel about one transaction has: the transaction, and the household's names.</summary>
public abstract class TransactionPanelBase : ProsperaPage
{
    protected const string Page = "/prospera/transactions";

    [Parameter] public Guid Id { get; set; }
    [Inject] protected ProsperaApiClient Api { get; set; } = null!;
    [Inject] protected PageState State { get; set; } = null!;
    [CascadingParameter] protected HttpContext Context { get; set; } = null!;

    /// <summary>Null until it is loaded.</summary>
    protected Transaction? Row { get; private set; }
    protected HouseholdNames Names { get; private set; } = null!;

    protected bool IsOpen => Names.IsOpen(Row!.AccountId);
    protected bool IsSplit => Row!.Parts.Count > 0;
    protected bool IsTransfer => Row!.TransferAccountId.Length > 0;
    /// <summary>To or from another transaction, not an account whose side isn't here.</summary>
    protected bool IsLinked => Row!.TransferTransactionId.Length > 0;
    protected bool IsWaiting => TransferText.IsWaiting(Row!, Names);
    protected string Self => $"{Page}/{Row!.Id}";

    /// <summary>What it is, for the line under a panel's title. Its amount isn't broken after the sign.</summary>
    protected string What => $"{Row!.Description}, {MoneyText.Format(Row.AmountCents, plus: true).Replace("$", "\u2060$", StringComparison.Ordinal)} on {DayText.Short(Row.Date)}";

    protected override async Task OnInitializedAsync()
    {
        var ct = Context.RequestAborted;
        var (row, names) = (Api.GetTransactionAsync(Id.ToString(), ct), HouseholdNames.LoadAsync(Api, ct));
        await Task.WhenAll(row, names);
        Names = await names;
        var found = await row;
        await LoadAsync(found, ct);
        Row = found;
    }

    /// <summary>Anything more a panel needs, before any of it shows.</summary>
    protected virtual Task LoadAsync(Transaction row, CancellationToken ct) => Task.CompletedTask;
}
