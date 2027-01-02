using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;

namespace Foyer.Host.Parts;

/// <summary>
/// A part's addresses answer only while it's on and open to this person. Otherwise the answer is the same as for a page that
/// doesn't exist, so it gives nothing away. It comes before each page's own rules, whose refusal would say the page is there. Its assets
/// are public files and always answer. Someone without a role here is left to those rules, which send them to sign in.
/// </summary>
internal sealed class PartGate(RequestDelegate next, ModuleSet modules, PartsStore parts)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // The first time only: an error page is drawn by coming through here again, and the failure was the part's.
        if (context.Items.TryAdd(Telemetry.PartTag, true))
        {
            var part = PartOf(context.Request.Path, modules) ?? "home";
            Activity.Current?.SetTag(Telemetry.PartTag, part);
            context.Features.Get<IHttpMetricsTagsFeature>()?.Tags.Add(new(Telemetry.PartTag, part));
            // Begun before anybody knew which home it's for (HomeGate), unlike what's asked meanwhile.
            if (CurrentHome.IdOrNone is { } home)
            {
                Activity.Current?.SetTag(Telemetry.HomeTag, home.ToString());
                context.Features.Get<IHttpMetricsTagsFeature>()?.Tags.Add(Telemetry.Home);
            }
        }

        if (PartOf(context.Request.Path, modules) is { } id && !IsAsset(context.Request.Path)
            && (context.User.IsMember() || context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null))
        {
            if (await parts.StateAsync(id, context.User, ct: context.RequestAborted) == PartState.Hidden)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // For the policies that come next, and for pages deciding what to show.
            if (context.User.IsMember()) context.User.AddIdentity(new Allowed(await parts.PermissionsAsync(id, context.User, context.RequestAborted)));
        }

        await next(context);
    }

    /// <summary>The part an address belongs to, if any.</summary>
    public static string? PartOf(PathString path, ModuleSet modules)
    {
        var first = (path.Value ?? "").Split('/', 3) is [_, var piece, ..] ? piece : "";
        return modules.Known.FirstOrDefault(m => string.Equals(m.Id, first, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private static bool IsAsset(PathString path) => path.Value!.Split('/', 4) is [_, _, "_assets", _];
}
