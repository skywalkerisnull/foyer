using System.Collections.Concurrent;
using System.Text;
using Feeding.Data;
using Feeding.Services.Lumen;
using Foyer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Api;

/// <summary>An answer being written.</summary>
internal sealed class Answering
{
    private readonly Lock held = new();
    private readonly StringBuilder text = new();
    private readonly List<string> steps = [];

    public void Add(LumenChunk chunk)
    {
        lock (held)
        {
            if (chunk.Kind == LumenChunkKind.Delta) text.Append(chunk.Text);
            else if (chunk.Kind == LumenChunkKind.Activity) steps.Add(chunk.Text);
        }
    }

    public (string Text, IReadOnlyList<string> Steps) SoFar
    {
        get { lock (held) return (text.ToString(), [.. steps]); }
    }
}

/// <summary>
/// Answers under way, one for each conversation. They go on when whoever asked has left the page, and are only in memory: what was
/// being answered when the program stopped is a question without an answer, which can be asked again.
/// </summary>
internal sealed partial class Answers(IServiceScopeFactory scopes, IHostApplicationLifetime life, ILogger<Answers> log)
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<(Guid Home, int Conversation), Answering> underWay = new();

    private static (Guid, int) Mine(int conversation) => (CurrentHome.Id, conversation);

    public Answering? Of(int conversation) => underWay.GetValueOrDefault(Mine(conversation));

    /// <summary>Takes the conversation, for <see cref="Start"/> or <see cref="Release"/>. False when it's being answered.</summary>
    public bool Take(int conversation) => underWay.TryAdd(Mine(conversation), new());

    public void Release(int conversation) => underWay.TryRemove(Mine(conversation), out _);

    public void Start(int conversation, int question, TimeZoneInfo zone)
    {
        // Nothing of the request goes along but which home and whose it is: it's over long before the answer is.
        var (home, baby) = (CurrentHome.Id, WhoseRecords.Baby);
        using (ExecutionContext.SuppressFlow()) _ = Task.Run(() => AnswerAsync(home, baby, conversation, question, zone));
    }

    private async Task AnswerAsync(Guid home, int baby, int conversation, int question, TimeZoneInfo zone)
    {
        using var here = CurrentHome.Be(home);
        using var whose = WhoseRecords.Of(baby);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(life.ApplicationStopping);
            limit.CancelAfter(Longest);
            var answering = underWay[Mine(conversation)];
            await Telemetry.RoundAsync("feeding", "answer", async () =>
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ZonedSession>().Zone = zone;
                await foreach (var chunk in scope.ServiceProvider.GetRequiredService<ChatService>().AnswerAsync(question, limit.Token)) answering.Add(chunk);
            });
        }
#pragma warning disable CA1031 // Whatever it was, the question is then one without an answer, and the page says so.
        catch (Exception e)
#pragma warning restore CA1031
        {
            // Not the message: it can hold what was asked.
            Failed(log, e.GetType().Name);
        }
        finally
        {
            Release(conversation);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An answer didn't finish: {Kind}")]
    private static partial void Failed(ILogger log, string kind);
}
