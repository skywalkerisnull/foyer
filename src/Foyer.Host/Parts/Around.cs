using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Foyer.Host.Parts;

/// <summary>Draws what a part puts round its own pages (<see cref="IHasAround"/>). In a scope and a renderer of its own, so one that fails or dawdles leaves the page as it was.</summary>
internal sealed partial class Around(ModuleSet modules, IServiceScopeFactory scopes, ILoggerFactory logs)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    private readonly ILogger log = logs.CreateLogger<Around>();

    /// <summary>Both at once. Null is nothing to show: the part has none, runs elsewhere, or it didn't work.</summary>
    public async Task<(MarkupString? Above, MarkupString? Beside)> OfAsync(string part, CancellationToken ct)
    {
        if (modules.Here.FirstOrDefault(m => m.Info.Id == part) is not IHasAround has) return (null, null);
        var (above, beside) = (DrawAsync(part, has.Above, ct), DrawAsync(part, has.Beside, ct));
        return (await above, await beside);
    }

    private async Task<MarkupString?> DrawAsync(string part, Type? what, CancellationToken ct)
    {
        if (what is null) return null;
        try
        {
            // On another thread: one that blocks holds the page up no longer than one that waits.
            var html = await Task.Run(() => RenderAsync(what), ct).WaitAsync(Limit, ct);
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
    private async Task<string> RenderAsync(Type what)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, logs);
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync(what)).ToHtmlString());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Part}'s {Component} took too long, so its page was drawn without it")]
    private partial void LogSlow(string part, string component);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Part}'s {Component} failed, so its page was drawn without it")]
    private partial void LogFailed(Exception e, string part, string component);
}
