using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>On the page (and its form) where a sign-in chooses its person, so works without one.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ChoosesPersonAttribute : Attribute;

/// <summary>On a page, and its forms, that works before a sign-in has chosen its person as well as after: clearing Prospera takes that choice away from everybody.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class WorksForAnyoneAttribute : Attribute;

/// <summary>
/// Finds who is signed in before a page, form or export runs (<see cref="PageState.Me"/>). A sign-in linked to nobody is sent to
/// "Which of these is you?", and from there to the page it wanted. Their date is found too (<see cref="PersonClock"/>).
/// </summary>
internal static class LinkedPerson
{
    public static async ValueTask<object?> RequireAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        await IsReadyAsync(invocation.HttpContext, isPage: false) ? await next(invocation) : Results.Empty;

    /// <summary>False when the browser has been sent elsewhere, so that there is nothing more to do.</summary>
    public static async Task<bool> IsReadyAsync(HttpContext context, bool isPage)
    {
        var state = context.RequestServices.GetRequiredService<PageState>();
        // A refused form's page has it from the form.
        if (state.Me is not null) return true;
        await context.RequestServices.GetRequiredService<PersonClock>().FindAsync(context.RequestAborted);
        state.MayChange = context.User.May(ProsperaPolicies.Change);
        var api = context.RequestServices.GetRequiredService<ProsperaApiClient>();
        // Your name shows in the colour that goes by your place among everyone.
        var (me, people) = (api.GetMeAsync(context.RequestAborted), api.ListPeopleAsync(context.RequestAborted));
        await Task.WhenAll(me, people);
        (state.Me, state.People) = (await me, await people);
        var isLinked = state.Me.Person is not null;
        if (context.GetEndpoint()?.Metadata.GetMetadata<ChoosesPersonAttribute>() is not null)
        {
            if (!isPage || !isLinked) return true;
            context.Response.GoTo(LocalUrl.Safe(context.Request.Query["return"]));
            return false;
        }

        if (isLinked || context.GetEndpoint()?.Metadata.GetMetadata<WorksForAnyoneAttribute>() is not null) return true;
        context.Response.GoTo("/prospera/choose?return=" + Uri.EscapeDataString(FormPage.Of(context)));
        return false;
    }
}
