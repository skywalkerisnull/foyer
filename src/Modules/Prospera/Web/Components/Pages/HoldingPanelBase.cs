using Microsoft.AspNetCore.Components;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web.Components.Pages;

/// <summary>What each panel about one holding has: what is held, and the household's names. The account must be open, unless the panel only shows something.</summary>
public abstract class HoldingPanelBase : ProsperaPage
{
    [Parameter] public Guid Account { get; set; }
    [Parameter] public Guid Security { get; set; }
    [Inject] protected ProsperaApiClient Api { get; set; } = null!;
    [Inject] protected HouseholdClock Clock { get; set; } = null!;
    [Inject] protected PersonClock Mine { get; set; } = null!;
    [CascadingParameter] protected HttpContext Context { get; set; } = null!;

    /// <summary>Null until it is loaded.</summary>
    protected GetHoldingResponse? All { get; private set; }
    protected Holding Holding => All!.Holding;
    protected HouseholdNames Names { get; private set; } = null!;
    /// <summary>The household's, for figures. The date a form starts with is <c>Mine.Today</c>.</summary>
    protected DateOnly Today { get; private set; }
    protected string Page => ShareText.Link($"{Account}", $"{Security}");
    /// <summary>"VAS, in Index funds", under a panel's title.</summary>
    protected string What => $"{Holding.Security.Code}, in {Names.AccountName($"{Account}")}";

    protected bool IsOpen => Names.IsOpen($"{Account}");
    /// <summary>Whether it has something to show for a closed account too, with nothing that changes it.</summary>
    protected virtual bool ShowsClosed => false;

    protected override async Task OnInitializedAsync()
    {
        var ct = Context.RequestAborted;
        Today = Clock.Today();
        var (names, found) = (HouseholdNames.LoadAsync(Api, ct), Api.GetHoldingAsync($"{Account}", $"{Security}", HoldingPeriod.All, ct));
        await Task.WhenAll(names, found);
        Names = await names;
        if (!IsOpen && !ShowsClosed) throw new ApiNotFoundException();
        await LoadAsync(await found, ct);
        All = await found;
    }

    /// <summary>Anything more a panel needs, before any of it shows.</summary>
    protected virtual Task LoadAsync(GetHoldingResponse found, CancellationToken ct) => Task.CompletedTask;
}
