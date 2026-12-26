using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;

namespace Prospera.Server.Web;

/// <summary>On the page (and its form) where a sign-in chooses its person, so works without one.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ChoosesPersonAttribute : Attribute;

/// <summary>
/// Finds who is signed in before a page or form runs (<see cref="PageState.Me"/>). A sign-in linked to nobody is sent to
/// "Which of these is you?", and from there to the page it wanted.
/// </summary>
internal sealed class PersonMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, PageState state, ProsperaApiClient api)
    {
        var metadata = context.GetEndpoint()?.Metadata;
        var isPage = metadata?.GetMetadata<ComponentTypeMetadata>() is not null;
        if (metadata is null || metadata.GetMetadata<IAllowAnonymous>() is not null || (!isPage && metadata.GetMetadata<FormPageMetadata>() is null))
        {
            await next(context);
            return;
        }

        // The top of every page has your name, in the colour that goes by your place among everyone.
        var (me, people) = (api.GetMeAsync(context.RequestAborted), api.ListPeopleAsync(context.RequestAborted));
        await Task.WhenAll(me, people);
        (state.Me, state.People) = (await me, await people);
        var isLinked = state.Me.Person is not null;
        if (metadata.GetMetadata<ChoosesPersonAttribute>() is not null)
        {
            if (isPage && isLinked)
            {
                context.Response.GoTo(LocalUrl.Safe(context.Request.Query["return"]));
                return;
            }
        }
        else if (!isLinked)
        {
            context.Response.GoTo("/choose?return=" + Uri.EscapeDataString(FormPage.Of(context)));
            return;
        }
        else if (isPage && !context.Request.IsHtmx() && !context.Request.IsFetchedPage())
        {
            state.ChangeWasLost = SignInAgain.TakeLostChange(context);
        }

        await next(context);
    }
}
