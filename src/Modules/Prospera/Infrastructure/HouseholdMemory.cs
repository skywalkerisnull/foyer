using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Auth;
using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// Answers that take a while to work out, kept in the server's memory until any record, the date or a setting changes. Each is kept with the
/// <see cref="HouseholdVersion"/> and the settings in force it was worked out from, and given only to who asks at those, so nothing has to say what
/// it depends on or clear it. What is worked out goes by the home's settings alone (<see cref="HomeChoices"/>): what a person or a screen has of their own is part of the question. Both people see everything, so they share it. An assistant sees less (ADR-0004): what is worked out for one is kept
/// apart, by who asks and not by the question, so no caller has to remember to. Nothing says in the clear what was asked or answered, here or in Valkey.
/// </summary>
public sealed class HouseholdMemory(IServiceScopeFactory scopes, HouseholdClock clock, IHostApplicationLifetime lifetime, IHttpContextAccessor http, HomeChoices home, HomeMemory memory, ILogger<HouseholdMemory> logger)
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
    /// <summary>A day, as the date is part of what it's kept by.</summary>
    private static readonly TimeSpan For = TimeSpan.FromDays(1);

    // A comparison over thirty years holds some 280 MB while it is worked out, and uses every processor. Several at once would be no
    // quicker, and more than the server has room for. So it's one for all homes, and they take turns.
    private readonly HomesInTurn turns = new();

    /// <summary>For each home, what's being worked out in this container, and which answers it asked to have kept. The answers themselves are in <see cref="HomeMemory"/>.</summary>
    private readonly ConcurrentDictionary<Guid, Going> homes = new();

    private Going Mine => homes.GetOrAdd(CurrentHome.Id, _ => new());

    private sealed class Going
    {
        // Held for as long as something is worked out for an assistant, also when whoever asked has given up. Another is refused meanwhile, not
        // queued, so there is never more than one of theirs and a page waits for one of its home's at most.
        public readonly SemaphoreSlim AssistantTurns = new(1);
        public readonly Lock Gate = new();
        public readonly Dictionary<Key, Task> UnderWay = [];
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
        var (mine, kind) = (Mine, new Remembered<T>(What, For, bytes) { Shared = true });
        Task<T> answer;
        lock (mine.Gate)
        {
            if (mine.Held != now)
            {
                // Nobody can ask at the version before again. Who still waits for one of its answers gets it.
                foreach (var old in mine.Answers.Values) old.Forget();
                mine.Answers.Clear();
                mine.UnderWay.Clear();
                mine.Held = now;
            }

            if (mine.Answers.TryGetValue(key, out var there)) there.LastAsked = ++mine.Turn;
            if (NameOf(now, key) is { } name && memory.Find(kind, name) is { } known) return known;
            if (mine.UnderWay.TryGetValue(key, out var others)) answer = (Task<T>)others;
            else
            {
                if (key.ForAssistant && !mine.AssistantTurns.Wait(0, CancellationToken.None)) throw RpcErrors.Precondition(Busy);
                var given = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                mine.UnderWay.Add(key, answer = given.Task);
                Observe(answer);
                _ = Task.Run(() => AnswerAsync(mine, now, key, kind, read, given), CancellationToken.None);
            }
        }

        if (!waits && !key.ForAssistant && !answer.IsCompletedSuccessfully) throw RpcErrors.NotReady();
        return await answer.WaitAsync(ct);
    }

    /// <summary>The same for a call, which says whether it waits.</summary>
    internal Task<T> AskAsync<T>(ProsperaDbContext db, object question, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, Func<T, long> bytes, ServerCallContext call) where T : class =>
        AskAsync(db, question, read, bytes, call.CancellationToken, call.RequestHeaders.Get(OnlyRemembered) is null);

    /// <summary>Everyone may have given up by the time it fails.</summary>
    private static void Observe(Task task) => _ = task.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>Gives the answer to everybody who waits, then has it kept: nobody waits for Valkey to have it. Until it's kept it's still under way, so the next to ask gets this one.</summary>
    private async Task AnswerAsync<T>(Going mine, Moment asked, Key question, Remembered<T> kind, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read, TaskCompletionSource<T> given) where T : class
    {
        var turn = question.ForAssistant ? mine.AssistantTurns : null;
        try
        {
            // Another container may have it.
            if (NameOf(asked, question) is { } name && await memory.LookAsync(kind, name) is { } known)
            {
                Count(mine, asked, question, kind, known);
                turn?.Release();
                given.SetResult(known);
                return;
            }

            var (result, stays) = await WorkOutAsync(asked, question, read);
            var kept = stays ? KeepAsync(mine, asked, question, kind, result) : Task.CompletedTask;
            if (kept.IsCompleted) Over(mine, question, given.Task);
            turn?.Release();
            given.SetResult(result);
            await kept;
        }
        catch (Exception e) when (!given.Task.IsCompleted)
        {
            Over(mine, question, given.Task);
            turn?.Release();
            given.SetException(e);
        }
        catch (Exception e)
        {
            // It was given. That it couldn't be kept is for the memory to say.
            logger.LogDebug(e, "An answer couldn't be kept.");
        }
        finally
        {
            Over(mine, question, given.Task);
        }
    }

    private static void Over(Going mine, Key question, Task answer)
    {
        lock (mine.Gate)
        {
            if (mine.UnderWay.GetValueOrDefault(question) == answer) mine.UnderWay.Remove(question);
        }
    }

    private async Task<(T Result, bool Stays)> WorkOutAsync<T>(Moment asked, Key question, Func<IServiceProvider, CancellationToken, Task<Func<Task<T>>>> read) where T : class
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
        return (result, seen == asked && IsStill(asked));
    }

    /// <summary>A part of an answer that others need too, read in the transaction of whoever needs it first and sees this moment. Never shared with another container: a plan isn't made to be written out.</summary>
    internal async Task<T> ShareAsync<T>(Moment seen, Key question, Func<Task<T>> read, long bytes) where T : class
    {
        var (going, mine, kind) = (Mine, new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously), new Remembered<T>("prospera.parts", For, _ => bytes));
        Task<T>? others = null;
        lock (going.Gate)
        {
            // Once there is a newer moment, this one's parts are nobody else's.
            if (going.Held == seen)
            {
                if (going.Answers.TryGetValue(question, out var there)) there.LastAsked = ++going.Turn;
                if (NameOf(seen, question) is { } name && memory.Find(kind, name) is { } known) return known;
                if (going.UnderWay.TryGetValue(question, out var there2)) others = (Task<T>)there2;
                else going.UnderWay.Add(question, mine.Task);
            }
            else mine = null!;
        }

        if (others is not null) return await others;
        if (mine is null) return await read();
        Observe(mine.Task);
        try
        {
            var result = await read();
            if (IsStill(seen)) await KeepAsync(going, seen, question, kind, result);
            mine.SetResult(result);
            return result;
        }
        catch (Exception e)
        {
            mine.TrySetException(e);
            throw;
        }
        finally
        {
            Over(going, question, mine.Task);
        }
    }

    private async Task<Moment> NowAsync(ProsperaDbContext db, CancellationToken ct) => new(await HouseholdVersion.ReadAsync(db, ct), clock.Today(), home.InForce());

    /// <summary>Whether the date and the settings, which no transaction holds still, are what they were.</summary>
    private bool IsStill(Moment moment) => clock.Today() == moment.Today && home.InForce() == moment.Choices;

    private async Task KeepAsync<T>(Going mine, Moment moment, Key question, Remembered<T> kind, T result) where T : class
    {
        if (NameOf(moment, question) is { } name && Count(mine, moment, question, kind, result)) await memory.KeepAsync(kind, name, result);
    }

    /// <summary>Whether this home has room for it. One that would be over its limit by itself is given but not kept; else those asked for longest ago make room.</summary>
    private bool Count<T>(Going mine, Moment moment, Key question, Remembered<T> kind, T result) where T : class
    {
        var (most, mostBytes, bytes) = (home.Get(ProsperaSettings.ForecastsRemembered), home.Get(ProsperaSettings.ForecastMemory) * 1_000_000L, kind.Weighs(result));
        if (bytes > mostBytes || NameOf(moment, question) is not { } name) return false;
        lock (mine.Gate)
        {
            if (mine.Held != moment) return false;
            mine.Answers[question] = new() { Bytes = bytes, LastAsked = ++mine.Turn, Forget = () => Observe(memory.ForgetAsync(kind, name).AsTask()) };
            while (mine.Answers.Count > most || mine.Answers.Values.Sum(a => a.Bytes) > mostBytes)
            {
                var (oldest, answer) = mine.Answers.MinBy(a => a.Value.LastAsked);
                mine.Answers.Remove(oldest);
                answer.Forget();
            }
        }

        return true;
    }

    /// <summary>What an answer is kept by: everything it goes by, and nothing that can be read. Null for a question that's nobody else's.</summary>
    private static string? NameOf(Moment moment, Key question)
    {
        if (question.Question is not (string or IMessage or ITuple or ValueType)) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in new object?[] { moment.Version, moment.Today, moment.Choices, question.Sight?.Asker, question.Sight?.ToString(), question.Question }) Add(part);
        return Convert.ToHexStringLower(hash.GetHashAndReset());

        // Each after its length, so that no two read the same.
        void Add(object? part)
        {
            if (part is ITuple several)
            {
                Say($"{several.Length}");
                for (var i = 0; i < several.Length; i++) Add(several[i]);
                return;
            }

            Say(part switch
            {
                null => "-",
                string text => "s" + text,
                IMessage message => $"{message.Descriptor.FullName} {Convert.ToBase64String(message.ToByteArray())}",
                DateOnly day => $"DateOnly {day.DayNumber.ToString(CultureInfo.InvariantCulture)}",
                bool or int or long or Guid => $"{part.GetType().Name} {Convert.ToString(part, CultureInfo.InvariantCulture)}",
                _ => throw new ArgumentException($"Nothing says how a {part.GetType().Name} is written in a question."),
            });
        }

        void Say(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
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

    /// <summary>One that's kept: what it takes, when it was last asked for, and how to have it forgotten.</summary>
    private sealed class Answer
    {
        public long Bytes { get; init; }
        public long LastAsked { get; set; }
        public required Action Forget { get; init; }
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
