using Foyer.Host.Parts;

namespace Foyer.Host.Due;

/// <summary>
/// Whatever somebody changes may be what a part's own work goes by, so that looks again: a part's after a request to that part, and everything's after one to Foyer itself, which has the settings, the people and what they may do.
/// It isn't asked what was changed: a look too many costs a few questions. In the container that does the work, not one that passes it on.
/// </summary>
internal sealed class Touches(RequestDelegate next, ModuleSet modules, DueTimes due, TimeProvider clock, ILogger<Touches> log)
{
    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(1);

    public async Task InvokeAsync(HttpContext context)
    {
        var part = PartGate.PartOf(context.Request.Path, modules);
        // A stranger changes nothing, and is to be able to set nothing going.
        if (!context.User.IsMember() || part is not null && modules.Remote.ContainsKey(part))
        {
            await next(context);
            return;
        }

        await TryAsync(() => due.UsedAsync(context.RequestAborted));
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method) || Auth.AuthSetup.IsHubRequest(context.Request))
        {
            await next(context);
            return;
        }

        // Before it too: a container that stops once it's saved, and before it can say so, is made up for.
        await TryAsync(() => due.TouchAsync(part, clock.GetUtcNow() + Soon, context.RequestAborted));
        try
        {
            await next(context);
        }
        finally
        {
            await TryAsync(() => due.TouchAsync(part, clock.GetUtcNow(), CancellationToken.None));
        }
    }

    /// <summary>Nobody's change fails for this. Without it, it's looked at within the hour.</summary>
    private async Task TryAsync(Func<Task> say)
    {
        try
        {
            await say();
        }
        catch (Exception e)
        {
            log.LogWarning("Couldn't bring forward what's due: {Why}", e.GetType().Name);
        }
    }
}
