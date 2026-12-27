using Microsoft.AspNetCore.Components;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web.Components.Pages;

/// <summary>What each panel about one account has: the account, and the household's names.</summary>
public abstract class AccountPanelBase : ProsperaPage
{
    [Parameter] public Guid Id { get; set; }
    [Inject] protected ProsperaApiClient Api { get; set; } = null!;
    [Inject] protected HouseholdClock Clock { get; set; } = null!;
    [Inject] protected PersonClock Mine { get; set; } = null!;
    [CascadingParameter] protected HttpContext Context { get; set; } = null!;

    /// <summary>Null until it is loaded.</summary>
    protected Account? Account { get; private set; }
    protected HouseholdNames Names { get; private set; } = null!;
    /// <summary>The household's, for figures. The date a form starts with is <c>Mine.Today</c>.</summary>
    protected DateOnly Today { get; private set; }

    protected string Page => $"/prospera/accounts/{Id}";
    protected bool IsOpen => Account!.ClosedOn is null;
    protected bool FromValues => Account!.Source == BalanceSource.Values;
    protected bool HasTransactions => Account!.Source == BalanceSource.Transactions;

    protected override async Task OnInitializedAsync()
    {
        Today = Clock.Today();
        Names = await HouseholdNames.LoadAsync(Api, Context.RequestAborted);
        var found = Names.Account($"{Id}") ?? throw new ApiNotFoundException();
        await LoadAsync(found, Context.RequestAborted);
        Account = found;
    }

    /// <summary>Anything more a panel needs, before any of it shows.</summary>
    protected virtual Task LoadAsync(Account account, CancellationToken ct) => Task.CompletedTask;
}
