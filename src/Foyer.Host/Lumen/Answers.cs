using System.Collections.Concurrent;
using System.Data.Common;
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
    /// <summary>What says that a row in the database is this one's.</summary>
    public Guid Holder { get; } = Guid.NewGuid();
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

/// <summary>How far an answer being written has got, here or in another container.</summary>
internal sealed record SoFar(string Text, IReadOnlyList<string> LookedAt);

/// <summary>
/// Answers under way, one a conversation. They go on when whoever asked has left the page. The container that writes one says so every second in <c>home.lumen_answering</c>, and how far it has got, so a page in any
/// other shows it too; taking the row away stops it. What was being answered when a container stopped is a question without an answer, which can be asked again: at once when it stopped as it should, and after
/// <see cref="Gone"/> when it died. Whoever asked is told (<see cref="UnfinishedAnswers"/>).
/// </summary>
internal sealed partial class Answers(IServiceScopeFactory scopes, IHttpContextAccessor accessor, IHostApplicationLifetime life, ISettings settings, TimeProvider clock, ILogger<Answers> log)
{
    private static readonly TimeSpan Says = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan Gone = TimeSpan.FromSeconds(20);
    private readonly ConcurrentDictionary<(Guid Home, Guid Talk), Answering> underWay = new();

    private static (Guid, Guid) Mine(Guid talk) => (CurrentHome.Id, talk);

    /// <summary>None when it isn't being answered anywhere.</summary>
    public async Task<SoFar?> OfAsync(Guid talk, CancellationToken ct)
    {
        if (underWay.GetValueOrDefault(Mine(talk)) is { } here) return new(here.Text, here.LookedAt);
        var since = DateTimeOffset.UtcNow - Gone;
        return await AskAsync(db => db.LumenAnswering.AsNoTracking().Where(a => a.ConversationId == talk && a.SaidAt >= since).Select(a => new SoFar(a.Text, a.LookedAt)).FirstOrDefaultAsync(ct));
    }

    /// <summary>Takes the conversation, for <see cref="Start"/> or <see cref="ReleaseAsync"/>. False when it's being answered, here or in another container.</summary>
    public async Task<bool> TakeAsync(Guid talk, Guid person, string? subject)
    {
        var mine = new Answering(person, subject);
        if (!underWay.TryAdd(Mine(talk), mine)) return false;
        var taken = false;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var before = now - Gone;
            taken = await AskAsync(async db =>
            {
                // Not cut off with the request: written down and then not known to be, it would be nobody's for a while. Those left half way, by a container that died, go at the home's next question.
                await db.LumenAnswering.Where(a => a.SaidAt < before).ExecuteDeleteAsync(CancellationToken.None);
                return await db.InsertMissingAsync(new LumenAnsweringEntity { ConversationId = talk, Holder = mine.Holder, Subject = subject, SaidAt = now }, CancellationToken.None) == 1;
            });
            return taken;
        }
        finally
        {
            if (!taken) underWay.TryRemove(Mine(talk), out _);
        }
    }

    public async Task ReleaseAsync(Guid talk)
    {
        if (!underWay.TryRemove(Mine(talk), out var mine)) return;
        try
        {
            await AskAsync(db => db.LumenAnswering.Where(a => a.ConversationId == talk && a.Holder == mine.Holder).ExecuteDeleteAsync(CancellationToken.None));
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException)
        {
            // It's taken for stopped in a little while.
            NotSaid(log, e.GetType().Name);
        }
    }

    /// <summary>The conversation has been deleted: nobody wants the answer. Another container that's writing it finds its row gone.</summary>
    public async Task StopAsync(Guid talk, CancellationToken ct)
    {
        underWay.GetValueOrDefault(Mine(talk))?.Stop.Cancel();
        await AskAsync(db => db.LumenAnswering.Where(a => a.ConversationId == talk).ExecuteDeleteAsync(ct));
    }

    /// <summary>They've signed out: their sign-in isn't used any more, and nobody is there to read it. In this container that's in any home, and in the others in the home they signed out from.</summary>
    public async Task StopAllAsync(string? subject)
    {
        if (subject is null) return;
        foreach (var live in underWay.Values.Where(a => a.Subject == subject)) live.Stop.Cancel();
        if (CurrentHome.IdOrNone is null) return;
        try
        {
            await AskAsync(db => db.LumenAnswering.Where(a => a.Subject == subject).ExecuteDeleteAsync(CancellationToken.None));
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException)
        {
            // Nobody is kept from signing out.
            NotSaid(log, e.GetType().Name);
        }
    }

    /// <summary>Says every second that it's going on and how far it has got, until it's over. Its row gone, it's been stopped from another container.</summary>
    private async Task SayAsync(Guid talk, Answering live, CancellationToken over)
    {
        while (true)
        {
            await Task.Delay(Says, over).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (over.IsCancellationRequested) return;
            try
            {
                var (text, lookedAt, now) = (live.Text, live.LookedAt.ToArray(), DateTimeOffset.UtcNow);
                if (await AskAsync(db => db.LumenAnswering.Where(a => a.ConversationId == talk && a.Holder == live.Holder)
                    .ExecuteUpdateAsync(a => a.SetProperty(x => x.Text, text).SetProperty(x => x.LookedAt, lookedAt).SetProperty(x => x.SaidAt, now), over)) > 0) continue;
                live.Stop.Cancel();
                return;
            }
            catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException or OperationCanceledException)
            {
                if (!over.IsCancellationRequested) NotSaid(log, e.GetType().Name);
            }
        }
    }

    private async Task<T> AskAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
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
        using var over = new CancellationTokenSource();
        var saying = SayAsync(asking.Talk.Id, live, over.Token);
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
            await over.CancelAsync();
            await saying;
            await ReleaseAsync(asking.Talk.Id);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "How far an answer of Lumen's is couldn't be written down: {Kind}")]
    private static partial void NotSaid(ILogger log, string kind);
}
