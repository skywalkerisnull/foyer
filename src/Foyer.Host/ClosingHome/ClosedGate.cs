using Foyer.Host.Auth;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.Host.ClosingHome;

/// <summary>An address that works while the home is closed.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class WhileClosedAttribute : Attribute;

/// <summary>
/// In a home that's closed nothing works but signing in and out, taking a copy of everything, and opening it again (ADR-0028, section 11). Everything else goes to the page that says so, and an app or an assistant is refused.
/// In one that's deleted not even those do. Parts are only reached through the front, so this is there alone.
/// </summary>
internal sealed class ClosedGate(RequestDelegate next, ClosedHomes closed)
{
    public const string Page = "/closed", Why = "This home is closed. An adult in it can open it again in Foyer.";

    private static readonly object Closed = new();

    /// <summary>For the pages that work while it's closed: nothing else is there to go to.</summary>
    public static bool IsClosed(HttpContext context) => context.Items.ContainsKey(Closed);

    public async Task InvokeAsync(HttpContext context)
    {
        // Whoever isn't signed in is only ever asked to, and isn't told.
        if (CurrentHome.IdOrNone is not { } home || !context.User.IsMember())
        {
            await next(context);
            return;
        }

        var at = context.GetEndpoint()?.Metadata;
        var anyone = at?.GetMetadata<IAllowAnonymous>() is not null;
        ClosedHome? said;
        try
        {
            said = await closed.OfAsync(home, context.RequestAborted);
        }
        catch (PartsUnknownException) when (anyone)
        {
            // The page that says something's wrong mustn't need what is.
            await next(context);
            return;
        }

        if (said is null)
        {
            await next(context);
            return;
        }

        // The frame around a page shows none of the home's.
        context.Items[WhoGate.Asking] = context.Items[Closed] = true;
        var saysSo = at?.GetMetadata<SaysClosedAttribute>() is not null;
        if (anyone || saysSo || at?.GetMetadata<BeforeSayingWhoAttribute>() is not null || !said.IsDeleted && at?.GetMetadata<WhileClosedAttribute>() is not null) await next(context);
        else await WhoGate.RefuseAsync(context, Page, Why);
    }
}

/// <summary>An address that says whether the home is closed, which works when it's deleted too.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class SaysClosedAttribute : Attribute;
