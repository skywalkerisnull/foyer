using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Auth;
using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// Answers that take a while to work out, kept in the server's memory until any record, the date or a setting changes. Each is kept with the
/// <see cref="HouseholdVersion"/> and the settings in force it was worked out from, and given only to who asks at those, so nothing has to say what
/// it depends on or clear it. What is worked out goes by the home's settings alone (<see cref="HomeChoices"/>): what a person or a screen has of their own is part of the question. Both people see everything, so they share it. An assistant sees less (ADR-0004): what is worked out for one is kept
/// apart, by who asks and not by the question, so no caller has to remember to. It is never written anywhere.
/// </summary>
public sealed class HouseholdMemory(IServiceScopeFactory scopes, HouseholdClock clock, IHostApplicationLifetime lifetime, IHttpContextAccessor http, HomeChoices home, HomeMemory memory)
{
    /// <summary>About how many bytes of memory a message takes for each one it is sent as: small numbers are sent in less.</summary>
    public const long BytesEach = 4;

    /// <summary>
    /// A header for a caller who would rather show something else than wait: what isn't remembered is begun and refused with
    /// <see cref="RpcErrors.NotReady"/>, so that whoever asks next gets it the sooner. It is for pages: an assistant always waits.
    /// </summary>
    public const string OnlyRemembered = "prospera-only-remembered";

    /// <summary>What an assistant is told while another answer is worked out for one.</summary>
    public const string Busy = "Prospera is busy with another forecast for an assistant. Wait a little, then try again.";

    private const string What = "prospera.answers";

    // A comparison over thirty years holds some 280 MB while it is worked out, and uses every processor. Several at once would be no
    // quicker, and more than the server has room for. So it's one for all homes, and they take turns.
    private readonly HomesInTurn turns = new();

    /// <summary>This home's. Forgotten while one is being worked out, whoever waits for that still gets it.</summary>
    private Remembered Mine => memory.Of(What, () => new Remembered());

    private sealed class Remembered
    {
        // Held for as long as something is worked out for an assistant, also when whoever asked has given up. Another is refused meanwhile, not
        // queued, so there is never more than one of theirs and a page waits for one of its home's at most.
        public readonly SemaphoreSlim AssistantTurns = new(1);
        public readonly Lock Gate = new();
        public readonly Dictionary<Key, Answer> Answers = [];
        public Moment? Held;
        public long Turn;
    }

    /// <summary>How many answers have been worked out, for tests.</summary>
    internal int WorkedOut => Volatile.Read(ref workedOut);
    private int workedOut;

    /// <summary>What is kept now, for tests.</summary>
    internal (int Count, long Bytes) Kept
    {
        get { var mine = Mine; lock (mine.Gate) return (mine.Answers.Count, mine.Answers.Values.Sum(a => a.Bytes)); }
    }

    /// <summary>
    /// The answer to a question, worked out once for everyone who asks it meanwhile. Whoever gives up doesn't end it for the others.
    /// A refusal goes to all of them, and isn't kept.
    /// </summary>
    /// <param name="db">Reads the version. It must not be in a transaction, which could see what nobody else does yet.</param>
    /// <param name="question">Equal for the same question.</param>
    /// <param name="read">
    /// Reads everything the answer needs, from services of its own whose context is in a transaction that sees one moment. What it
    /// returns does the rest, without the database, when it is its turn: one answer at a time.
    /// </param>
    /// <param name="bytes">About how much memory an answer takes.</param>
    /// <param name="waits">Whether to wait for one that isn't remembered. An assistant does in any case, so none can begin work and go on asking.</param>
    /// <param name="ct">Gives up waiting.</param>
    internal async Task<T> AskAsync<T>(ProsperaDbContext db, object question, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes, CancellationToken ct, bool waits = true) where T : class
    {
        // Read here, in the request: the work goes on after it may have ended.
        var key = new Key(SightOf(db), question);
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("Ask before a transaction, not in one.");
        var now = await NowAsync(db, ct);
        Answer answer;
        var mine = Mine;
        lock (mine.Gate)
        {
            if (mine.Held != now)
            {
                // Nobody can ask at the version before again. Who still waits for one of its mine.Answers gets it.
                mine.Answers.Clear();
                mine.Held = now;
            }

            if (!mine.Answers.TryGetValue(key, out answer!))
            {
                if (key.ForAssistant && !mine.AssistantTurns.Wait(0, CancellationToken.None)) throw RpcErrors.Precondition(Busy);
                answer = new();
                mine.Answers.Add(key, answer);
                answer.Task = Task.Run(() => WorkOutAsync(mine, now, key, answer, read, bytes), CancellationToken.None);
                Observe(answer.Task);
            }

            answer.LastAsked = ++mine.Turn;
        }

        if (!waits && !key.ForAssistant && !answer.Task.IsCompletedSuccessfully) throw RpcErrors.NotReady();
        return await ((Task<T>)answer.Task).WaitAsync(ct);
    }

    /// <summary>The same for a call, which says whether it waits.</summary>
    internal Task<T> AskAsync<T>(ProsperaDbContext db, object question, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes, ServerCallContext call) where T : class =>
        AskAsync(db, question, read, bytes, call.CancellationToken, call.RequestHeaders.Get(OnlyRemembered) is null);

    /// <summary>Everyone may have given up by the time it fails.</summary>
    private static void Observe(Task task) => _ = task.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private async Task<T> WorkOutAsync<T>(Remembered mine, Moment asked, Key question, Answer answer, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes) where T : class
    {
        var (stays, size) = (false, 0L);
        try
        {
            var ct = lifetime.ApplicationStopping;
            Interlocked.Increment(ref workedOut);
            Func<Task<T>> finish;
            Moment seen;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
                if (question.Sight is { } sight) db.Narrow(sight);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                seen = await NowAsync(db, ct);
                if (question.Sight is not null) await db.ReadSeenAsync(ct);
                scope.ServiceProvider.GetRequiredService<HouseholdReading>().Begin(this, seen, question.Sight);
                finish = await read(scope.ServiceProvider, ct);
            }

            T result;
            using (await turns.WaitAsync(ct)) result = await finish();

            // Something may have been written or chosen since it was asked, or the day may have ended. This is then newer than was asked for, which
            // is a good answer, but not one of that moment.
            (stays, size) = (seen == asked && IsStill(asked), bytes(result));
            return result;
        }
        finally
        {
            if (question.ForAssistant) mine.AssistantTurns.Release();
            Finish(mine, question, answer, stays, size);
        }
    }

    /// <summary>A part of an answer that others need too, read in the transaction of whoever needs it first and sees this moment.</summary>
    internal async Task<T> ShareAsync<T>(Moment seen, Key question, Func<Task<T>> read, long bytes) where T : class
    {
        var (remembered, mine) = (Mine, new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously));
        Answer? answer = null;
        Task? others = null;
        lock (remembered.Gate)
        {
            // Once there is a newer moment, this one's parts are nobody else's.
            if (remembered.Held == seen)
            {
                if (remembered.Answers.TryGetValue(question, out var there)) (others, there.LastAsked) = (there.Task, ++remembered.Turn);
                else remembered.Answers.Add(question, answer = new() { Task = mine.Task, LastAsked = ++remembered.Turn });
            }
        }

        if (others is not null) return await (Task<T>)others;
        if (answer is null) return await read();
        Observe(mine.Task);
        var stays = false;
        try
        {
            var result = await read();
            stays = IsStill(seen);
            mine.SetResult(result);
            return result;
        }
        catch (Exception e)
        {
            mine.SetException(e);
            throw;
        }
        finally
        {
            Finish(remembered, question, answer, stays, bytes);
        }
    }

    private async Task<Moment> NowAsync(ProsperaDbContext db, CancellationToken ct) => new(await HouseholdVersion.ReadAsync(db, ct), clock.Today(), home.InForce());

    /// <summary>Whether the date and the settings, which no transaction holds still, are what they were.</summary>
    private bool IsStill(Moment moment) => clock.Today() == moment.Today && home.InForce() == moment.Choices;

    private void Finish(Remembered mine, Key question, Answer answer, bool stays, long bytes)
    {
        long all;
        lock (mine.Gate)
        {
            (answer.IsDone, answer.Bytes) = (true, bytes);
            if (mine.Answers.GetValueOrDefault(question) != answer) return;
            // One that would be over it by itself is given but not kept.
            var (most, mostBytes) = (home.Get(ProsperaSettings.ForecastsRemembered), home.Get(ProsperaSettings.ForecastMemory) * 1_000_000L);
            if (!stays || bytes > mostBytes) mine.Answers.Remove(question);
            else MakeRoom(mine.Answers, most, mostBytes);
            all = mine.Answers.Values.Sum(a => a.Bytes);
        }

        memory.Weighs(What, mine, all);
    }

    /// <summary>Forgets what was asked longest ago until the rest fits. What is still being worked out stays, so that it is worked out once.</summary>
    private static void MakeRoom(Dictionary<Key, Answer> answers, int most, long mostBytes)
    {
        while (answers.Count > most || answers.Values.Sum(a => a.Bytes) > mostBytes)
        {
            if (answers.Where(a => a.Value.IsDone).OrderBy(a => a.Value.LastAsked).Select(a => a.Key).FirstOrDefault() is not { } oldest) return;
            answers.Remove(oldest);
        }
    }

    internal static bool IsAssistant(IHttpContextAccessor http) => http.HttpContext?.User.IsAssistant() == true;

    /// <summary>What the asker sees. An assistant's request is narrowed before it gets here; one that isn't gets nothing.</summary>
    private Sight? SightOf(ProsperaDbContext db) => IsAssistant(http) == db.IsNarrowed ? db.Sight : throw new InvalidOperationException("Only an assistant's request is narrowed, and every one of them is.");

    /// <summary>What is asked, and whose records it is answered from: null for a person, who sees everyone's. Two assistants share an answer only when they see the same.</summary>
    internal sealed record Key(Sight? Sight, object Question)
    {
        public bool ForAssistant => Sight is not null;
    }

    /// <summary>The records, the date and the settings in force that an answer goes by.</summary>
    internal sealed record Moment(string Version, DateOnly Today, string Choices);

    private sealed class Answer
    {
        public Task Task { get; set; } = null!;
        public long Bytes { get; set; }
        public long LastAsked { get; set; }
        public bool IsDone { get; set; }
    }
}

/// <summary>
/// One of its own for each answer being worked out: lets the services that read for it share parts with other answers of the same
/// moment. Anywhere else, such as in a request that is changing something, nothing is shared.
/// </summary>
public sealed class HouseholdReading(IHttpContextAccessor http)
{
    private HouseholdMemory? memory;
    private HouseholdMemory.Moment? seen;

    private (Sight? Of, bool IsSet) sight;

    /// <summary>
    /// Whether this is read for an assistant, which is shown less. It is who asked first that counts: by the time the work is done, their
    /// request may be over.
    /// </summary>
    internal bool ForAssistant => sight.IsSet ? sight.Of is not null : HouseholdMemory.IsAssistant(http);

    internal void Begin(HouseholdMemory from, HouseholdMemory.Moment moment, Sight? to) => (memory, seen, sight) = (from, moment, (to, true));

    /// <param name="bytes">About how much memory it takes.</param>
    internal Task<T> ShareAsync<T>(object question, Func<Task<T>> read, long bytes) where T : class => memory is null ? read() : memory.ShareAsync(seen!, new(sight.Of, question), read, bytes);
}
