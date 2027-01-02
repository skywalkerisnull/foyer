using System.Data.Common;
using System.Diagnostics;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// A form post sent from a phone's queue of changes made offline carries the change's id. When the answer to one is lost the
/// phone sends it again: the second is answered 204 without being done. One that failed is forgotten, so it can be tried again.
/// The first may still be going: then the second waits a little to hear how it went, and is told 503, "not yet", if it can't. It's never told that something is done before it is, as the phone forgets it then.
/// It's the container that does the work that remembers, not one that passes it on. Another person's id is nobody's: they hear nothing of it.
/// </summary>
internal sealed partial class SentChanges(RequestDelegate next, Parts.ModuleSet modules, ISettings settings, IServiceScopeFactory scopes, ILogger<SentChanges> log)
{
    public const string Header = "X-Foyer-Change";
    /// <summary>On a 503 that only says to send it again in a while: Foyer is there (js/offline.js).</summary>
    public const string NotYet = "X-Foyer-Not-Yet";

    /// <summary>How often whoever does one says that they still are, and how long after that they must have stopped: a container can end half way.</summary>
    private static readonly TimeSpan Says = TimeSpan.FromSeconds(5), Gone = TimeSpan.FromSeconds(30);
    /// <summary>How long a second waits to hear how the first went, and how often it looks. It holds no connection in between.</summary>
    private static readonly TimeSpan Waits = TimeSpan.FromSeconds(5), Looks = TimeSpan.FromMilliseconds(250);

    public async Task InvokeAsync(HttpContext context)
    {
        if (IdOf(context.Request) is not { } id
            || (Parts.PartGate.PartOf(context.Request.Path, modules) is { } part && modules.Remote.ContainsKey(part)))
        {
            await next(context);
            return;
        }

        for (var waited = Stopwatch.StartNew(); ;)
        {
            if (await TakeAsync(id, context) is { } at)
            {
                await DoAsync(id, at, context);
                return;
            }

            // None: the first was refused or failed just now, so it's this one's to do.
            if (await LookAsync(id, context) is not { } there) continue;
            if (!there.Theirs)
            {
                await next(context);
                return;
            }

            if (there.Done)
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            if (waited.Elapsed > Waits)
            {
                // Only 500 or more leaves it on the phone, whichever build that has.
                WhoGate.NoErrorPage(context);
                context.Response.Headers[NotYet] = "1";
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            await Task.Delay(Looks, context.RequestAborted);
        }
    }

    private async Task DoAsync(Guid id, DateTimeOffset at, HttpContext context)
    {
        using var ended = new CancellationTokenSource();
        var saying = SayAsync(id, at, ended.Token);
        var done = false;
        // Its page may be left before the answer comes, which cuts the request off. What was begun is finished all the same: cut off half way, nobody could say whether it was done.
        context.RequestAborted = CancellationToken.None;
        try
        {
            await next(context);
            // A form refused goes back to its page with error= in the address: not done either, and the phone has to hear why if this answer is lost.
            done = context.Response.StatusCode < 400 && !Refused(context.Response.Headers.Location.ToString());
        }
        finally
        {
            await ended.CancelAsync();
            at = await saying;
            try
            {
                // Only while it's still this one's: if it was taken for stopped, another has it now.
                await AskAsync(scopes, db => db.Set<SentChangeEntity>().Where(c => c.Id == id && c.UnderWayAt == at) is var mine && done
                    ? mine.ExecuteUpdateAsync(c => c.SetProperty(x => x.UnderWayAt, (DateTimeOffset?)null), CancellationToken.None) : mine.ExecuteDeleteAsync(CancellationToken.None));
            }
            catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException)
            {
                // What was done is done, and is answered so.
                NotWritten(log, id, e);
            }
        }
    }

    /// <summary>Says now and then that it's still going, until it ends. Returns the time it last wrote, which is what says it's this one's.</summary>
    private async Task<DateTimeOffset> SayAsync(Guid id, DateTimeOffset at, CancellationToken ended)
    {
        while (true)
        {
            await Task.Delay(Says, ended).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (ended.IsCancellationRequested) return at;
            try
            {
                var (last, now) = (at, Now());
                if (await AskAsync(scopes, db => db.Set<SentChangeEntity>().Where(c => c.Id == id && c.UnderWayAt == last).ExecuteUpdateAsync(c => c.SetProperty(x => x.UnderWayAt, now), CancellationToken.None)) == 1) at = now;
            }
            catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException)
            {
                NotWritten(log, id, e);
            }
        }
    }

    /// <summary>The time it was written down as this one's to do, when it's the first with this id, or the one before it stopped half way.</summary>
    private Task<DateTimeOffset?> TakeAsync(Guid id, HttpContext context) => AskAsync(scopes, async db =>
    {
        // Not cut off with the request: written down and then not known to be, it would be nobody's until it's taken for stopped.
        var (kept, ct, sender, now) = (TimeSpan.FromDays(settings.Get(ServerSettings.SentChangesKept)), CancellationToken.None, SenderOf(context), Now());
        var (old, stopped) = (now - kept, now - Gone);
        // Not this one, however old: it has been done.
        await db.Set<SentChangeEntity>().Where(c => c.ReceivedAt < old && c.Id != id).ExecuteDeleteAsync(ct);
        return await db.InsertMissingAsync(new SentChangeEntity { Id = id, ReceivedAt = now, SentBy = sender, UnderWayAt = now }, ct) == 1
            || await db.Set<SentChangeEntity>().Where(c => c.Id == id && c.SentBy == sender && c.UnderWayAt < stopped).ExecuteUpdateAsync(c => c.SetProperty(x => x.UnderWayAt, now), ct) == 1 ? now : (DateTimeOffset?)null;
    });

    /// <summary>As PostgreSQL keeps it, to the millionth of a second, so that it can be compared.</summary>
    private static DateTimeOffset Now() => DateTimeOffset.UtcNow is var now ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)) : default;

    private static bool Refused(string to) => to.IndexOf('?') is >= 0 and var at && Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(to[at..].Split('#')[0]).ContainsKey("error");

    /// <summary>Whether this is a change the same person sent before and that was done, for what would refuse it before it gets here.</summary>
    public static async Task<bool> IsRepeatAsync(HttpContext context) => IdOf(context.Request) is { } id && await LookAsync(id, context) is { Theirs: true, Done: true };

    private static Guid? IdOf(HttpRequest request) => HttpMethods.IsPost(request.Method) && Guid.TryParse(request.Headers[Header], out var id) ? id : null;

    private sealed record There(bool Theirs, bool Done);

    // Null when there's no such change. One from before senders were kept is anybody's: calling it new could do it twice.
    private static Task<There?> LookAsync(Guid id, HttpContext context)
    {
        var sender = SenderOf(context);
        return AskAsync(context.RequestServices.GetRequiredService<IServiceScopeFactory>(), db => db.Set<SentChangeEntity>().Where(c => c.Id == id).Select(c => new There(c.SentBy == null || c.SentBy == sender, c.UnderWayAt == null)).FirstOrDefaultAsync(context.RequestAborted));
    }

    private static string? SenderOf(HttpContext context) => PeopleRules.Read(context.User)?.Subject;

    /// <summary>Apart from the request's own context: whatever becomes of that, this is written down.</summary>
    private static async Task<T> AskAsync<T>(IServiceScopeFactory scopes, Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "How far the change {Id} is couldn't be written down.")]
    private static partial void NotWritten(ILogger log, Guid id, Exception why);
}
