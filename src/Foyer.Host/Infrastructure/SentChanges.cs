using System.Collections.Concurrent;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// A form post sent from a phone's queue of changes made offline carries the change's id. When the answer to one is lost the
/// phone sends it again: the second is answered 204 without being done. One that failed is forgotten, so it can be tried again.
/// It's the container that does the work that remembers, not one that passes it on. Another person's id is nobody's: they hear nothing of it.
/// </summary>
internal sealed class SentChanges(RequestDelegate next, Parts.ModuleSet modules, ISettings settings, IServiceScopeFactory scopes)
{
    public const string Header = "X-Foyer-Change";

    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> going = new();

    public async Task InvokeAsync(HttpContext context)
    {
        if (IdOf(context.Request) is not { } id
            || (Parts.PartGate.PartOf(context.Request.Path, modules) is { } part && modules.Remote.ContainsKey(part)))
        {
            await next(context);
            return;
        }

        // Sent again while the first is still being done, as when somebody goes to another page meanwhile: nobody knows yet whether that one is refused, and "done" would have the phone forget it.
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        while (going.GetOrAdd(id, mine) is var first && first != mine) await first.Task.WaitAsync(context.RequestAborted);
        try
        {
            await OnceAsync(id, context);
        }
        finally
        {
            going.TryRemove(id, out _);
            mine.SetResult();
        }
    }

    private async Task OnceAsync(Guid id, HttpContext context)
    {
        if (!await KeepAsync(id, context))
        {
            if (await IsTheirsAsync(id, context) == false) await next(context);
            else context.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        var done = false;
        try
        {
            await next(context);
            // A form refused goes back to its page with error= in the address: not done either, and the phone has to hear why if this answer is lost.
            done = context.Response.StatusCode < 400 && !Refused(context.Response.Headers.Location.ToString());
        }
        finally
        {
            if (!done) await AskAsync(scopes, db => db.Set<SentChangeEntity>().Where(c => c.Id == id).ExecuteDeleteAsync(CancellationToken.None));
        }
    }

    /// <summary>Whether it's the first with this id. Whoever gets it in does the change. Never broken off: an id written down by a request that then went no further would be called done for good.</summary>
    private Task<bool> KeepAsync(Guid id, HttpContext context) => AskAsync(scopes, async db =>
    {
        var (kept, ct) = (TimeSpan.FromDays(settings.Get(ServerSettings.SentChangesKept)), CancellationToken.None);
        // Not this one, however old: it has been done.
        await db.Set<SentChangeEntity>().Where(c => c.ReceivedAt < DateTimeOffset.UtcNow - kept && c.Id != id).ExecuteDeleteAsync(ct);
        return await db.InsertMissingAsync(new SentChangeEntity { Id = id, ReceivedAt = DateTimeOffset.UtcNow, SentBy = SenderOf(context) }, ct) == 1;
    });

    private static bool Refused(string to) => to.IndexOf('?') is >= 0 and var at && Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(to[at..].Split('#')[0]).ContainsKey("error");

    /// <summary>Whether this is a change the same person sent before and that was done, for what would refuse it before it gets here.</summary>
    public static async Task<bool> IsRepeatAsync(HttpContext context) => IdOf(context.Request) is { } id && await IsTheirsAsync(id, context) == true;

    private static Guid? IdOf(HttpRequest request) => HttpMethods.IsPost(request.Method) && Guid.TryParse(request.Headers[Header], out var id) ? id : null;

    // Null when there's no such change. One from before senders were kept is anybody's: calling it new could do it twice.
    private static Task<bool?> IsTheirsAsync(Guid id, HttpContext context)
    {
        var sender = SenderOf(context);
        return AskAsync(context.RequestServices.GetRequiredService<IServiceScopeFactory>(), db => db.Set<SentChangeEntity>().Where(c => c.Id == id).Select(c => (bool?)(c.SentBy == null || c.SentBy == sender)).FirstOrDefaultAsync(context.RequestAborted));
    }

    private static string? SenderOf(HttpContext context) => PeopleRules.Read(context.User)?.Subject;

    /// <summary>Apart from the request's own context: whatever becomes of that, this is written down.</summary>
    private static async Task<T> AskAsync<T>(IServiceScopeFactory scopes, Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }
}
