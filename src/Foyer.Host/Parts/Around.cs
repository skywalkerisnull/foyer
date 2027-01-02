using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http.Features;

namespace Foyer.Host.Parts;

/// <summary>
/// Draws what a part puts round its own pages (<see cref="IHasAround"/>). In a scope, a renderer and a request of its own, so one that fails or dawdles leaves the page as it was. The page's own request isn't for more
/// than one thread: its query, cookies and items are made the first time they're read, and it's used for another once the page is done.
/// </summary>
internal sealed partial class Around(ModuleSet modules, ISettings settings, IServiceScopeFactory scopes, IHttpContextAccessor accessor, ILoggerFactory logs)
{
    private readonly ILogger log = logs.CreateLogger<Around>();

    /// <summary>All at once. Null is nothing to show: the part has none, runs elsewhere, or it didn't work.</summary>
    public async Task<(MarkupString? Named, MarkupString? Above, MarkupString? Beside)> OfAsync(string part, HttpContext page, CancellationToken ct)
    {
        if (modules.Here.FirstOrDefault(m => m.Info.Id == part) is not IHasAround has || (has.Named ?? has.Above ?? has.Beside) is not { } any) return (null, null, null);
        DefaultHttpContext forNamed, forAbove, forBeside;
        try
        {
            // All before any is drawn, while nobody else has the page's.
            var token = await AccessTokenHandler.TokenAsync(page);
            (forNamed, forAbove, forBeside) = (Like(page, token), Like(page, token), Like(page, token));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFailed(e, part, any.Name);
            return (null, null, null);
        }

        var (named, above, beside) = (DrawAsync(part, has.Named, forNamed, ct), DrawAsync(part, has.Above, forAbove, ct), DrawAsync(part, has.Beside, forBeside, ct));
        return (await named, await above, await beside);
    }

    /// <summary>A request that says what the page's does, and shares nothing with it that's made or changed as it's read. What's answered to it goes nowhere.</summary>
    private static DefaultHttpContext Like(HttpContext page, string? token)
    {
        var like = new DefaultHttpContext { User = page.User, TraceIdentifier = page.TraceIdentifier, RequestAborted = page.RequestAborted };
        var (from, to) = (page.Request, like.Request);
        (to.Method, to.Protocol, to.Scheme, to.Host, to.PathBase, to.Path, to.QueryString) = (from.Method, from.Protocol, from.Scheme, from.Host, from.PathBase, from.Path, from.QueryString);
        // The cookies are among them, and are read from there.
        foreach (var (name, value) in from.Headers) to.Headers[name] = value;
        foreach (var (name, value) in from.RouteValues) to.RouteValues[name] = value;
        foreach (var (key, value) in page.Items) like.Items[key] = value;
        (like.Connection.RemoteIpAddress, like.Connection.RemotePort) = (page.Connection.RemoteIpAddress, page.Connection.RemotePort);
        // A form that was sent has been read by the page, and can't be read twice. Its fields only: a file is a stream, which is for one.
        if (page.Features.Get<IFormFeature>()?.Form is { } form) like.Features.Set<IFormFeature>(new FormFeature(new FormCollection(form.ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase))));
        like.SetEndpoint(page.GetEndpoint());
        AccessTokenHandler.Keep(like, token);
        return like;
    }

    private async Task<MarkupString?> DrawAsync(string part, Type? what, DefaultHttpContext request, CancellationToken ct)
    {
        if (what is null) return null;
        var home = CurrentHome.Id;
        try
        {
            // On another thread: one that blocks holds the page up no longer than one that waits. Nothing flows there with it, as giving it a request of its own would otherwise take the page's away.
            Task<string> drawing;
            var activity = Activity.Current;
            using (ExecutionContext.SuppressFlow()) drawing = Task.Run(() => RenderAsync(home, what, request, activity), ct);
            var html = await drawing.WaitAsync(settings.AnswerWithin(), ct);
            return string.IsNullOrWhiteSpace(html) ? null : new MarkupString(html);
        }
        catch (TimeoutException)
        {
            LogSlow(part, what.Name);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFailed(e, part, what.Name);
        }

        return null;
    }

    /// <summary>Left behind when it's slow, it still puts away what it used once it ends.</summary>
    private async Task<string> RenderAsync(Guid home, Type what, DefaultHttpContext request, Activity? activity)
    {
        using var here = CurrentHome.Be(home);
        await using var scope = scopes.CreateAsyncScope();
        (request.RequestServices, accessor.HttpContext, Activity.Current) = (scope.ServiceProvider, request, activity);
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, logs);
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync(what)).ToHtmlString());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Part}'s {Component} took too long, so its page was drawn without it")]
    private partial void LogSlow(string part, string component);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Part}'s {Component} failed, so its page was drawn without it")]
    private partial void LogFailed(Exception e, string part, string component);
}
