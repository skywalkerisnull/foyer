using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Lumen;

/// <summary>An answer being written, as far as it has got.</summary>
internal sealed class Answering(Guid person, string? subject)
{
    /// <summary>Their sign-in.</summary>
    public string? Subject { get; } = subject;
    private readonly Lock held = new();
    private readonly StringBuilder text = new();
    private readonly List<string> lookedAt = [];
    private Func<string, string> back = t => t;

    public Guid Person { get; } = person;
    /// <summary>What's sent for it. None until everything that has to be hidden is known.</summary>
    public Outgoing? Going { get; set; }
    public CancellationTokenSource Stop { get; } = new();

    /// <summary>What it says between one look and the next is for the meantime: only the last is the answer.</summary>
    public void Begin()
    {
        lock (held) text.Clear();
    }

    public void Add(string piece, Func<string, string> names)
    {
        lock (held)
        {
            text.Append(piece);
            back = names;
        }
    }

    public void Looked(string title)
    {
        lock (held) if (!lookedAt.Contains(title)) lookedAt.Add(title);
    }

    public string Text
    {
        get { lock (held) return back(text.ToString()).Trim(); }
    }

    public IReadOnlyList<string> LookedAt
    {
        get { lock (held) return [.. lookedAt]; }
    }
}

/// <summary>Who asks and with what, held only while the answer is written.</summary>
internal sealed record Asking(LumenConversationEntity Talk, long Question, Guid Person, DateOnly Day, ClaimsPrincipal User, string Token);

/// <summary>
/// Answers under way, one a conversation. They go on when whoever asked has left the page, and are only in memory: what was being answered when
/// Foyer stopped is a question without an answer, which can be asked again. Whoever asked is told (<see cref="UnfinishedAnswers"/>).
/// </summary>
internal sealed partial class Answers(IServiceScopeFactory scopes, IHttpContextAccessor accessor, IHostApplicationLifetime life, ISettings settings, TimeProvider clock, ILogger<Answers> log)
{
    private readonly ConcurrentDictionary<(Guid Home, Guid Talk), Answering> underWay = new();

    private static (Guid, Guid) Mine(Guid talk) => (CurrentHome.Id, talk);

    public Answering? Of(Guid talk) => underWay.GetValueOrDefault(Mine(talk));

    /// <summary>Takes the conversation, for <see cref="Start"/> or <see cref="Release"/>. False when it's being answered.</summary>
    public bool Take(Guid talk, Guid person, string? subject) => underWay.TryAdd(Mine(talk), new(person, subject));

    public void Release(Guid talk) => underWay.TryRemove(Mine(talk), out _);

    /// <summary>The conversation has been deleted: nobody wants the answer.</summary>
    public void Stop(Guid talk) => Of(talk)?.Stop.Cancel();

    /// <summary>They've signed out: their sign-in isn't used any more, in any home, and nobody is there to read it.</summary>
    public void StopAll(string? subject)
    {
        foreach (var live in underWay.Values.Where(a => subject is not null && a.Subject == subject)) live.Stop.Cancel();
    }

    public void Start(Asking asking)
    {
        // Nothing of the request goes along but which home it's for: it's over long before the answer is.
        var home = CurrentHome.Id;
        using (ExecutionContext.SuppressFlow()) _ = Task.Run(() => AnswerAsync(home, asking));
    }

    private async Task AnswerAsync(Guid home, Asking asking)
    {
        using var here = CurrentHome.Be(home);
        var live = underWay[Mine(asking.Talk.Id)];
        try
        {
            using var longest = new CancellationTokenSource(settings.Get(ServerSettings.LumenAnswer), clock);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(life.ApplicationStopping, live.Stop.Token, longest.Token);
            await Telemetry.RoundAsync("home", "lumen answer", () => WriteAsync(asking, live, limit.Token));
        }
#pragma warning disable CA1031 // Whatever it was, the question is then one without an answer, and the page says so.
        catch (Exception e)
#pragma warning restore CA1031
        {
            DidntFinish(log, e.GetType().Name);
        }
        finally
        {
            Release(asking.Talk.Id);
        }
    }

    private async Task WriteAsync(Asking asking, Answering live, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        // The parts' clients take the person's token from the request being answered. This stands in for it, with nothing else of theirs.
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = asking.User };
        http.Request.Headers.Authorization = "Bearer " + asking.Token;
        accessor.HttpContext = http;
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        string? problem = null;
        try
        {
            var written = await scope.ServiceProvider.GetRequiredService<LumenWriter>().WriteAsync(asking.Talk, asking.Question, live, async end =>
            {
                await db.LumenUse.Where(u => u.PersonId == asking.Person && u.Day == asking.Day)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.TokensSent, x => x.TokensSent + end.Sent).SetProperty(x => x.TokensWritten, x => x.TokensWritten + end.Written), CancellationToken.None);
            }, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var answer = new LumenMessageEntity { ConversationId = asking.Talk.Id, Text = LumenText.Clean(written.Text), LookedAt = [.. live.LookedAt], Kept = written.Kept, CutShort = written.CutShort, At = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() };
            db.LumenMessages.Add(answer);
            await db.SaveChangesAsync(ct);
            foreach (var draft in written.Drafts) draft.MessageId = answer.Id;
            db.LumenDrafts.AddRange(written.Drafts);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return;
        }
        catch (NoAnswerException e)
        {
            problem = e.Message;
        }
        catch (OperationCanceledException) when (!life.ApplicationStopping.IsCancellationRequested && !live.Stop.IsCancellationRequested)
        {
            problem = "It took too long.";
        }
        catch (OperationCanceledException) when (live.Stop.IsCancellationRequested)
        {
            // They signed out, or the conversation is gone and nothing is there to be said of. Left as it is, it would be taken for one that Foyer broke off.
            problem = "You signed out before it finished.";
        }
        finally
        {
            // A question that never left cost nothing. One that did counts whatever became of it, and so does one stopped by whoever asked, or stopping each in time would be a way to have any number.
            if (live.Going is not { Went: true } && !live.Stop.IsCancellationRequested) await db.LumenUse.Where(u => u.PersonId == asking.Person && u.Day == asking.Day && u.Answers > 0).ExecuteUpdateAsync(u => u.SetProperty(x => x.Answers, x => x.Answers - 1), CancellationToken.None);
            accessor.HttpContext = null;
        }

        await db.LumenMessages.Where(m => m.Id == asking.Question).ExecuteUpdateAsync(m => m.SetProperty(x => x.Problem, problem), CancellationToken.None);
        DidntFinish(log, nameof(NoAnswerException));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An answer of Lumen's didn't finish: {Kind}")]
    private static partial void DidntFinish(ILogger log, string kind);
}
