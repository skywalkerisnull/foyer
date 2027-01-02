using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.RateLimiting;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Mcp;

/// <summary>What a tool says about its call for the record: the dates asked about and how many rows it gave. Never a figure. There is one for each call.</summary>
public sealed class AssistantNote
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int Rows { get; set; }

    /// <summary>Whose records the API's answers were from, as it said with each. More than one when that changed between them.</summary>
    public ISet<string> Seen { get; } = new HashSet<string>(StringComparer.Ordinal);

    internal void Clear()
    {
        (From, To, Rows) = (null, null, 0);
        Seen.Clear();
    }
}

/// <summary>How many calls Prospera's tools answer in a minute, all assistants together.</summary>
internal sealed record AssistantLimit(int PerMinute = 60);

/// <summary>Holds them to it.</summary>
internal sealed class AssistantPace(AssistantLimit limit) : IDisposable
{
    private readonly FixedWindowRateLimiter window = new(new() { PermitLimit = limit.PerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    public bool Take()
    {
        using var lease = window.AttemptAcquire();
        return lease.IsAcquired;
    }

    public void Dispose() => window.Dispose();
}

/// <summary>
/// Lets each person's assistants ask for one forecast at a time. The work itself is held to one by <see cref="HouseholdMemory"/>, which goes on
/// when its caller has given up.
/// </summary>
internal sealed class AssistantTurns
{
    /// <summary>The tools that run a forecast. Goals are held against one.</summary>
    private static readonly HashSet<string> Forecasts = ["get_forecast", "compare_what_ifs", "try_what_if", "list_goals"];

    private readonly ConcurrentDictionary<(Guid Home, SignIn Person), bool> busy = [];

    /// <returns>The turn, to dispose of when the tool is done; null when this person's assistant has one already.</returns>
    public IDisposable? Take(string tool, SignIn person)
    {
        var mine = (CurrentHome.Id, person);
        return !Forecasts.Contains(tool) ? new Turn(() => { }) : busy.TryAdd(mine, true) ? new Turn(() => busy.TryRemove(mine, out _)) : null;
    }

    private sealed class Turn(Action done) : IDisposable
    {
        public void Dispose() => done();
    }
}

/// <summary>Why an assistant gets no answer, in words for it and the person. They never quote what is stored.</summary>
internal sealed class AssistantRefusal(string message) : Exception(message);

/// <summary>
/// Stands before every tool, inside it. It answers only an assistant that Foyer let in, and has each call written down before its answer leaves: Prospera's API does that, and says there and then whether
/// the person still agrees, and whose records the answer leaves out. When the call can't be recorded, there is no answer. Prospera may run in another container, so this asks its API and never its database.
/// </summary>
internal sealed class AssistantGate(ProsperaApiClient api, AssistantNote note, AssistantTurns turns, AssistantPace pace, IHttpContextAccessor accessor, ILogger<AssistantGate> logger)
{
    private const string NotLinked = "This sign-in isn't linked to a person in Prospera. Open Prospera, sign in and choose who you are.";
    private const string NotAgreed =
        "You haven't let AI assistants in, or the time you allowed it for is over. Each person turns it on for themselves in Prospera, on their profile page.";
    private const string OthersChanged = "Someone in the household allowed or stopped AI assistants a moment ago, so this would be from the wrong records. Ask again.";
    private const string NotAnAssistant = "Prospera's tools answer only an AI assistant that the person it asks for has agreed to.";
    private const string TooOften = "Assistants have asked Prospera too much in the last minute. Wait a minute, then go on.";
    private const string BadArgument = "An argument is missing or isn't of the right form. Check them against the tool's description.";
    private const string Unexpected = "Something went wrong in Prospera, and there is no answer.";
    private const string MayBeDone = " It may have been done all the same: look at how things are before you try again.";

    /// <summary>Runs a tool for the call Foyer let through. A refusal is an <see cref="McpException"/>, which its server passes on as it is.</summary>
    /// <param name="call">The call, for which tool it is and what it was given.</param>
    /// <param name="run">Works the answer out.</param>
    public async Task<Answer<T>> RunAsync<T>(RequestContext<CallToolRequestParams> call, Func<Task<T>> run)
    {
        var person = Caller();
        var tool = McpSetup.Find(call.Params!.Name) ?? throw new McpException("There is no such tool.");
        if (!pace.Take()) throw new McpException(TooOften);
        note.Clear();

        // One no tool has is refused, not ignored: it may have been what was meant.
        var (answer, refusal) = call.Params.Arguments?.Keys.All(tool.Arguments.Contains) == false ? (default, BadArgument) : await InTurnAsync(tool.Name, person, run);
        if (refusal == Unexpected && tool.Changes) refusal += MayBeDone;
        var leftOut = await RecordAsync(tool, refusal);
        return new(answer!, tool.Changes || tool.IsOfEveryone || leftOut.Count == 0 ? null : Covers(leftOut));
    }

    /// <summary>
    /// What the person is asked before a tool does something. Foyer shows it to them and not to the assistant. Refused as the tool itself would be, so that nobody is asked while assistants aren't let in.
    /// </summary>
    public async Task<string?> AskAsync(string tool, Func<Task<string?>> says)
    {
        Caller();
        note.Clear();
        try
        {
            return await says();
        }
        catch (Exception ex)
        {
            await RecordAsync(McpSetup.Find(tool)!, Why(ex));
            throw;
        }
    }

    /// <summary>
    /// Whose assistant it is. Foyer's own assistant, which acts as the person, isn't one: nobody agreed to that, and Prospera's API would give it what it leaves out for assistants.
    /// </summary>
    private SignIn Caller() =>
        accessor.HttpContext?.User is { } user && user.IsAssistant() && SignIn.From(user) is { } person ? person : throw new McpException(NotAnAssistant);

    private async Task<(T? Answer, string? Refusal)> InTurnAsync<T>(string tool, SignIn person, Func<Task<T>> run)
    {
        using var turn = turns.Take(tool, person);
        if (turn is null) return (default, HouseholdMemory.Busy);
        try
        {
            return (await run(), null);
        }
        catch (Exception ex)
        {
            return (default, Why(ex));
        }
    }

    /// <summary>
    /// What an answer doesn't have, when not everyone agrees. It goes by who that is and by nothing else: whether they have any of it, or it would have changed the answer, isn't for the assistant to know.
    /// </summary>
    internal static string Covers(IReadOnlyList<string> leftOut)
    {
        var (names, one) = (string.Join(" and ", leftOut.Select(Said.Name)), leftOut.Count == 1);
        return $"Not the whole household: {names} {(one ? "hasn't" : "haven't")} let AI assistants in. Joint accounts are here, whoever pays from them. Left out, if there are any: accounts that are only theirs, "
            + "with their budget, income, bills, goals and what-ifs, and what is planned between those accounts and the ones here. So totals and forecasts are only of what is here, and a joint account can look emptier or fuller ahead than it will be. "
            + "Money that a joint account got from or sent to an account left out counts as from or to another budget, and what it bought for one of them as the household's.";
    }

    /// <summary>Has it written down, and refuses when the tool did or Prospera says that the answer may not be given. The names of those whose records it leaves out.</summary>
    private async Task<IReadOnlyList<string>> RecordAsync(ToolAbout tool, string? refusal)
    {
        RecordAssistantCallResponse recorded;
        try
        {
            recorded = await api.RecordAssistantCallAsync(new()
            {
                Tool = tool.Name, From = note.From.ToProto(), To = note.To.ToProto(), Rows = refusal is null ? note.Rows : 0, Refused = refusal is not null, Changed = tool.Changes && refusal is null, Seen = { note.Seen },
            }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log(ex);
            throw new McpException(tool.Changes && refusal is null ? Unexpected + MayBeDone : Unexpected);
        }

        var verdict = recorded.Verdict;
        if (verdict == AssistantVerdict.NotLinked) throw new McpException(NotLinked);
        if (verdict == AssistantVerdict.NotAgreed) throw new McpException(NotAgreed);
        if (verdict == AssistantVerdict.Changed) throw new McpException(OthersChanged);
        if (refusal is not null || verdict != AssistantVerdict.Give) throw new McpException(refusal ?? Unexpected);
        return recorded.LeftOut;
    }

    private string Why(Exception ex)
    {
        if (Explain(ex) is { } message) return message;
        Log(ex);
        return Unexpected;
    }

    private void Log(Exception ex) => logger.LogError(ex, "An assistant's call failed.");

    /// <summary>What the assistant is told; null for anything unexpected.</summary>
    private static string? Explain(Exception e) => e switch
    {
        AssistantRefusal or ApiPreconditionException => e.Message,
        ApiNotFoundException => "Not found. Take ids from the other tools; don't make them up.",
        ApiStaleException => "Someone changed it a moment ago. Look at how it is now, then try again if it is still wanted.",
        ApiForbiddenException => "That isn't allowed: this person may not change records in Prospera, or has just stopped assistants.",
        ApiUnauthorizedException => "The sign-in has run out. Connect to Prospera again.",
        ApiValidationException v => v.Fields.Count == 0 ? v.Message : string.Join("\n", v.Fields.Select(f => $"{f.Key}: {f.Value}")),
        // Their messages can quote what was given.
        JsonException or ArgumentException or McpException => BadArgument,
        _ => null,
    };
}
