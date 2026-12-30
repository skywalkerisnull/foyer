using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Mcp;

/// <summary>What a tool says about its call for the record: the dates asked about and how many rows it gave. Never a figure.</summary>
internal sealed class AssistantNote
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int Rows { get; set; }
}

/// <summary>
/// Lets each person's assistants ask for one forecast at a time. The work itself is held to one by <see cref="HouseholdMemory"/>, which goes on
/// when its caller has given up.
/// </summary>
internal sealed class AssistantTurns
{
    /// <summary>The tools that run a forecast. Goals are held against one.</summary>
    private static readonly HashSet<string> Forecasts = ["get_forecast", "compare_what_ifs", "try_what_if", "list_goals"];

    private readonly ConcurrentDictionary<Guid, bool> busy = [];

    /// <returns>The turn, to dispose of when the tool is done; null when this person's assistant has one already.</returns>
    public IDisposable? Take(string tool, Guid person) => !Forecasts.Contains(tool) ? new Turn(() => { }) : busy.TryAdd(person, true) ? new Turn(() => busy.TryRemove(person, out _)) : null;

    private sealed class Turn(Action done) : IDisposable
    {
        public void Dispose() => done();
    }
}

/// <summary>Why an assistant gets no answer, in words for it and the person. They never quote what is stored.</summary>
internal sealed class AssistantRefusal(string message) : Exception(message);

/// <summary>
/// Stands before every tool. It checks that everyone agrees, and writes each call down before its answer leaves. When the call can't be
/// recorded, there is no answer.
/// </summary>
internal sealed class AssistantGate(ProsperaDbContext db, CurrentPerson current, TimeProvider clock, AssistantNote note, AssistantTurns turns, ILogger<AssistantGate> logger)
{
    private const string NotLinked = "This sign-in isn't linked to a person in Prospera. Open Prospera, sign in and choose who you are.";
    private const string NotAgreed =
        "Not everyone in the household lets AI assistants in, or the time someone allowed it for is over. Each person turns it on for themselves in Prospera, on their profile page.";
    private const string Unexpected = "Something went wrong in Prospera, and there is no answer.";
    private const string MayBeDone = " It may have been done all the same: look at how things are before you try again.";

    /// <param name="tool">The tool's name; null when there is no such tool.</param>
    /// <param name="changes">Whether it changes something.</param>
    /// <param name="run">Runs it.</param>
    /// <param name="ct">Stops it.</param>
    public async ValueTask<CallToolResult> RunAsync(string? tool, bool changes, Func<ValueTask<CallToolResult>> run, CancellationToken ct)
    {
        try
        {
            var person = await current.GetAsync(ct);
            var result = person is null ? Refuse(NotLinked)
                : !(await db.AgreementsAsync(ct)).Allow(clock.GetUtcNow()) ? Refuse(NotAgreed)
                : tool is null ? Refuse("There is no such tool.")
                : await InTurnAsync(tool, person.Id, run);
            // Someone may have stopped it while the tool was working. What was changed by then was changed, and is recorded so.
            if (result.IsError != true && !changes && !(await db.AgreementsAsync(ct)).Allow(clock.GetUtcNow())) result = Refuse(NotAgreed);
            var refused = result.IsError == true;
            db.AssistantCalls.Add(new()
            {
                At = clock.GetUtcNow(), PersonId = person?.Id, PersonName = person?.DisplayName ?? "", Tool = tool ?? "",
                From = note.From, To = note.To, Rows = refused ? 0 : note.Rows, Refused = refused,
            });
            // Also when the assistant has stopped waiting.
            await db.SaveChangesAsync(CancellationToken.None);
            return result;
        }
        catch (Exception ex)
        {
            Log(ex);
            return Refuse(changes ? Unexpected + MayBeDone : Unexpected);
        }
    }

    private async ValueTask<CallToolResult> InTurnAsync(string tool, Guid person, Func<ValueTask<CallToolResult>> run)
    {
        using var turn = turns.Take(tool, person);
        return turn is null ? Refuse(HouseholdMemory.Busy) : await AnswerAsync(run);
    }

    private async ValueTask<CallToolResult> AnswerAsync(Func<ValueTask<CallToolResult>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception ex)
        {
            if (Explain(ex) is { } message) return Refuse(message);
            Log(ex);
            return Refuse(Unexpected);
        }
    }

    private void Log(Exception ex) => logger.LogError(ex, "An assistant's call failed.");

    private static CallToolResult Refuse(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    /// <summary>What the assistant is told; null for anything unexpected.</summary>
    private static string? Explain(Exception e) => e switch
    {
        AssistantRefusal or ApiPreconditionException => e.Message,
        ApiNotFoundException => "Not found. Take ids from the other tools; don't make them up.",
        ApiStaleException => "Someone changed it a moment ago. Look at how it is now, then try again if it is still wanted.",
        ApiForbiddenException => "That isn't allowed: this person may not change records in Prospera, or someone in the household has just stopped assistants.",
        ApiUnauthorizedException => "The sign-in has run out. Connect to Prospera again.",
        ApiValidationException v => v.Fields.Count == 0 ? v.Message : string.Join("\n", v.Fields.Select(f => $"{f.Key}: {f.Value}")),
        // The SDK's, about arguments. Its message can quote them.
        JsonException or ArgumentException or McpException => "An argument is missing or isn't of the right form. Check them against the tool's description.",
        _ => null,
    };
}
