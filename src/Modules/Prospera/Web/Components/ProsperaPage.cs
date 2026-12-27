using Microsoft.AspNetCore.Components;

namespace Prospera.Server.Web.Components;

/// <summary>What every page of Prospera's is (<c>Pages/_Imports.razor</c>): <see cref="PageState"/> is filled in before it reads or shows anything.</summary>
public abstract class ProsperaPage : ComponentBase
{
    private bool isReady;

    [Inject] private IHttpContextAccessor Accessor { get; set; } = null!;

    public override async Task SetParametersAsync(ParameterView parameters)
    {
        // Before the first await: the parameters are gone after it.
        parameters.SetParameterProperties(this);
        if (!isReady && !await LinkedPerson.IsReadyAsync(Accessor.HttpContext!, isPage: true)) return;
        isReady = true;
        await base.SetParametersAsync(ParameterView.Empty);
    }
}
