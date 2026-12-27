using Microsoft.AspNetCore.Components;

namespace Prospera.Server.Web.Components;

/// <summary>What every page of Prospera's is (<c>Pages/_Imports.razor</c>): <see cref="PageState"/> is filled in before it reads or shows anything.</summary>
public abstract class ProsperaPage : ComponentBase
{
    /// <summary>In the address when Foyer says, above the page, that a change was lost because the session had ended.</summary>
    private const string Unsaved = "unsaved";

    private bool isReady;

    [Inject] private IHttpContextAccessor Accessor { get; set; } = null!;

    public override async Task SetParametersAsync(ParameterView parameters)
    {
        // Before the first await: the parameters are gone after it.
        parameters.SetParameterProperties(this);
        LeaveOutUnsaved(Accessor.HttpContext!.Request);
        if (!isReady && !await LinkedPerson.IsReadyAsync(Accessor.HttpContext!, isPage: true)) return;
        isReady = true;
        try
        {
            await base.SetParametersAsync(ParameterView.Empty);
        }
        catch (ApiNotFoundException) when (!Accessor.HttpContext!.Response.HasStarted)
        {
            // Foyer answers it with its page for what isn't there, but only while the answer has no type yet.
            Accessor.HttpContext.Response.ContentType = null;
            throw;
        }
    }

    /// <summary>Foyer's frame has said it by now. A page's links and forms keep its query, and would have it said again of a change that was saved.</summary>
    private static void LeaveOutUnsaved(HttpRequest request)
    {
        if (request.Query.ContainsKey(Unsaved)) request.QueryString = QueryString.Create(request.Query.Where(q => q.Key != Unsaved));
    }
}
