using System.Reflection;
using Feeding.Contracts.V1;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Web;

/// <summary>What's on for the child a page, a piece or a tool is about. The API refuses by itself; this is for not showing it.</summary>
public sealed class Uses(IFeatures features, FeedingClient api)
{
    public async Task<Used> OfAsync() => new(features, await api.WhoseAsync());

    /// <summary>For a child known already.</summary>
    public Used Of(Baby baby) => new(features, baby.Id);
    public Used Of(int? baby) => new(features, baby);

    /// <summary>The first that's off of what an address says it's of. Who it's about is only asked when that matters.</summary>
    public async Task<string?> OffInAsync(IReadOnlyCollection<object> says, HttpContext http)
    {
        var values = http.Request.RouteValues;
        var kind = (values["kind"] ?? values["name"])?.ToString();
        return new Used(features, null).OffIn(says, kind) ?? (Used.MayDiffer(says, kind) ? (await OfAsync()).OffIn(says, kind) : null);
    }

    /// <summary>"Solids is turned off for Wren in Foyer's settings." With one child, or off for everyone, nobody is named.</summary>
    public async Task<string> SaysAsync(string off) => Switches.SaysOf(off, features.On(off) ? await api.NameAsync() : "");

    /// <summary>Over the pieces of pages, as <see cref="FeedingPage"/> is over the pages.</summary>
    public static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var says = http.GetEndpoint()!.Metadata;
        // A form that was open when it was turned off goes on to the API, which refuses it: so it's said in the form, with all that was typed.
        var answersItself = says.GetMetadata<ByKindAttribute>() is not null && HttpMethods.IsPost(http.Request.Method) && http.Request.Path.Value!.EndsWith("/panel", StringComparison.Ordinal);
        if (!answersItself && await http.RequestServices.GetRequiredService<Uses>().OffInAsync(says, http) is not null) throw new ApiNotFoundException();
        return await next(context);
    }
}

/// <summary>
/// Every page of Feeding's (Pages/_Imports.razor). One whose feature is off for its child isn't there, as Foyer already has it when it's off for the household. A form for a new record is still
/// taken as far as the API, which refuses it: so what was typed isn't lost (Pages/Log.razor).
/// </summary>
public abstract class FeedingPage : ComponentBase
{
    [Inject] private Uses Asked { get; set; } = null!;
    [Inject] protected Ways Ways { get; private set; } = null!;
    [CascadingParameter] private HttpContext Http { get; set; } = null!;

    /// <summary>What's on for the child this page is about.</summary>
    protected Used On { get; private set; } = null!;

    /// <summary>What a form was sent for though it's off.</summary>
    protected string? TurnedOff { get; private set; }

    public override async Task SetParametersAsync(ParameterView parameters)
    {
        // All at once, before anything is waited for: they're only the renderer's until then.
        parameters.SetParameterProperties(this);
        var says = GetType().GetCustomAttributes().ToList();
        TurnedOff = await Asked.OffInAsync(says, Http);
        // As in Uses.FilterAsync.
        if (TurnedOff is not null && (!says.OfType<ByKindAttribute>().Any() || HttpMethods.IsGet(Http.Request.Method))) throw new ApiNotFoundException();

        On = await Asked.OfAsync();
        try
        {
            await base.SetParametersAsync(ParameterView.Empty);
        }
        catch (ApiValidationException) when (HttpMethods.IsGet(Http.Request.Method))
        {
            await AgainAsync(says);
        }
    }

    /// <summary>
    /// Something was turned off after the page had decided to ask for it, and the API refused. When that's all the page is about, it isn't there now. Otherwise it's drawn again without it: what's on is
    /// asked for afresh each time. Not for ever, as it may have been refused for something else.
    /// </summary>
    private async Task AgainAsync(IReadOnlyCollection<object> says)
    {
        for (var left = 3; ; left--)
        {
            if (await Asked.OffInAsync(says, Http) is not null) throw new ApiNotFoundException();
            try
            {
                await OnInitializedAsync();
                StateHasChanged();
                return;
            }
            catch (ApiValidationException) when (left > 1)
            {
                // Another, just then.
            }
        }
    }

    /// <summary>Sent by Foyer's queue, from a phone that had no connection.</summary>
    protected static bool Later(HttpContext http) => http.Request.Headers.ContainsKey("X-Foyer-Change");

    /// <summary>Where Foyer's queue reads why it was refused, and that it's to be kept (js/offline.js).</summary>
    protected static string KeptWith(string why) => QueryHelpers.AddQueryString("/", new Dictionary<string, string?> { ["error"] = why, ["keep"] = "1" });
}
