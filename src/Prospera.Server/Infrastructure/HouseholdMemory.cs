using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// Answers that take a while to work out, kept in the server's memory until any record or the date changes. Each is kept with the
/// <see cref="HouseholdVersion"/> it was worked out from, and given only to who asks at that version, so nothing has to say what
/// it depends on or clear it. Everyone sees everything, so both people share it. It is never written anywhere.
/// </summary>
public sealed class HouseholdMemory(IServiceScopeFactory scopes, HouseholdClock clock, IHostApplicationLifetime lifetime)
{
    /// <summary>What it keeps at most. An answer that would be over it by itself is given but not kept.</summary>
    public const int Most = 40;
    public const long MostBytes = 16_000_000;

    /// <summary>About how many bytes of memory a message takes for each one it is sent as: small numbers are sent in less.</summary>
    public const long BytesEach = 4;

    /// <summary>
    /// A header for a caller who would rather show something else than wait: what isn't remembered is begun and refused with
    /// <see cref="RpcErrors.NotReady"/>, so that whoever asks next gets it the sooner.
    /// </summary>
    public const string OnlyRemembered = "prospera-only-remembered";

    private readonly Lock gate = new();

    // A comparison over thirty years holds some 280 MB while it is worked out, and uses every processor. Several at once would be no
    // quicker, and more than the server has room for.
    private readonly SemaphoreSlim turns = new(1);
    private readonly Dictionary<object, Answer> answers = [];
    private Moment? held;
    private long turn;

    /// <summary>How many answers have been worked out, for tests.</summary>
    internal int WorkedOut => Volatile.Read(ref workedOut);
    private int workedOut;

    /// <summary>What is kept now, for tests.</summary>
    internal (int Count, long Bytes) Kept
    {
        get { lock (gate) return (answers.Count, answers.Values.Sum(a => a.Bytes)); }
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
    /// <param name="waits">Whether to wait for one that isn't remembered.</param>
    /// <param name="ct">Gives up waiting.</param>
    internal async Task<T> AskAsync<T>(ProsperaDbContext db, object question, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes, CancellationToken ct, bool waits = true) where T : class
    {
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("Ask before a transaction, not in one.");
        var now = new Moment(await HouseholdVersion.ReadAsync(db, ct), clock.Today());
        Answer answer;
        lock (gate)
        {
            if (held != now)
            {
                // Nobody can ask at the version before again. Who still waits for one of its answers gets it.
                answers.Clear();
                held = now;
            }

            if (!answers.TryGetValue(question, out answer!))
            {
                answer = new();
                answers.Add(question, answer);
                answer.Task = Task.Run(() => WorkOutAsync(now, question, answer, read, bytes), CancellationToken.None);
                Observe(answer.Task);
            }

            answer.LastAsked = ++turn;
        }

        if (!waits && !answer.Task.IsCompletedSuccessfully) throw RpcErrors.NotReady();
        return await ((Task<T>)answer.Task).WaitAsync(ct);
    }

    /// <summary>The same for a call, which says whether it waits.</summary>
    internal Task<T> AskAsync<T>(ProsperaDbContext db, object question, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes, ServerCallContext call) where T : class =>
        AskAsync(db, question, read, bytes, call.CancellationToken, call.RequestHeaders.Get(OnlyRemembered) is null);

    /// <summary>Everyone may have given up by the time it fails.</summary>
    private static void Observe(Task task) => _ = task.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private async Task<T> WorkOutAsync<T>(Moment asked, object question, Answer answer, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes) where T : class
    {
        var (stays, size) = (false, 0L);
        try
        {
            Interlocked.Increment(ref workedOut);
            var ct = lifetime.ApplicationStopping;
            Func<Task<T>> finish;
            Moment seen;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                seen = new(await HouseholdVersion.ReadAsync(db, ct), clock.Today());
                scope.ServiceProvider.GetRequiredService<HouseholdReading>().Begin(this, seen);
                finish = await read(scope.ServiceProvider, ct);
            }

            T result;
            await turns.WaitAsync(ct);
            try
            {
                result = await finish();
            }
            finally
            {
                turns.Release();
            }

            // Something may have been written since it was asked, or the day may have ended. This is then newer than was asked for, which
            // is a good answer, but not one of that moment.
            (stays, size) = (seen == asked && clock.Today() == asked.Today, bytes(result));
            return result;
        }
        finally
        {
            Finish(question, answer, stays, size);
        }
    }

    /// <summary>A part of an answer that others need too, read in the transaction of whoever needs it first and sees this moment.</summary>
    internal async Task<T> ShareAsync<T>(Moment seen, object question, Func<Task<T>> read, long bytes) where T : class
    {
        var mine = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Answer? answer = null;
        Task? others = null;
        lock (gate)
        {
            // Once there is a newer moment, this one's parts are nobody else's.
            if (held == seen)
            {
                if (answers.TryGetValue(question, out var there)) (others, there.LastAsked) = (there.Task, ++turn);
                else answers.Add(question, answer = new() { Task = mine.Task, LastAsked = ++turn });
            }
        }

        if (others is not null) return await (Task<T>)others;
        if (answer is null) return await read();
        Observe(mine.Task);
        var stays = false;
        try
        {
            var result = await read();
            stays = clock.Today() == seen.Today;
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
            Finish(question, answer, stays, bytes);
        }
    }

    private void Finish(object question, Answer answer, bool stays, long bytes)
    {
        lock (gate)
        {
            (answer.IsDone, answer.Bytes) = (true, bytes);
            if (answers.GetValueOrDefault(question) != answer) return;
            if (!stays || bytes > MostBytes) answers.Remove(question);
            else MakeRoom();
        }
    }

    /// <summary>Forgets what was asked longest ago until the rest fits. What is still being worked out stays, so that it is worked out once.</summary>
    private void MakeRoom()
    {
        while (answers.Count > Most || answers.Values.Sum(a => a.Bytes) > MostBytes)
        {
            if (answers.Where(a => a.Value.IsDone).OrderBy(a => a.Value.LastAsked).Select(a => a.Key).FirstOrDefault() is not { } oldest) return;
            answers.Remove(oldest);
        }
    }

    /// <summary>The records and the date that an answer goes by.</summary>
    internal sealed record Moment(string Version, DateOnly Today);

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
public sealed class HouseholdReading
{
    private HouseholdMemory? memory;
    private HouseholdMemory.Moment? seen;

    internal void Begin(HouseholdMemory from, HouseholdMemory.Moment moment) => (memory, seen) = (from, moment);

    /// <param name="bytes">About how much memory it takes.</param>
    internal Task<T> ShareAsync<T>(object question, Func<Task<T>> read, long bytes) where T : class => memory is null ? read() : memory.ShareAsync(seen!, question, read, bytes);
}
