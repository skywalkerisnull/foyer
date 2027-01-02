using System.Collections.Concurrent;
using Foyer;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prospera.Server;
using Prospera.Server.Feeds;

namespace Prospera.UnitTests;

/// <summary>
/// What Prospera does in the background, every one of its workers: a round that gave up waiting looks like a stop, and one that got out took the whole of Foyer with it. A new worker is here by itself,
/// and fails until its rounds begin with a scope of their own, as the others' do, and it can be made here.
/// </summary>
public sealed class BackgroundRoundTests
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Workers { get; } = [.. typeof(ProsperaModule).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(BackgroundService)) && !t.IsAbstract).Select(t => t.FullName!).Order()];

    [Theory]
    [MemberData(nameof(Workers))]
    public async Task A_round_that_gave_up_waiting_is_said_and_followed_by_the_next(string name)
    {
        using var rounds = new Rounds(name, _ => throw new TaskCanceledException());

        await rounds.Worker.StartAsync(Ct);
        await rounds.ReachedAsync(3);

        Assert.False(rounds.Worker.ExecuteTask!.IsCompleted);
        // Said each time, by its kind.
        Assert.True(rounds.Said.Count >= 2, $"It was said {rounds.Said.Count} times.");
        Assert.All(rounds.Said, s => Assert.Contains(nameof(TaskCanceledException), s, StringComparison.Ordinal));

        await rounds.Worker.StopAsync(Ct).WaitAsync(Longest, Ct);
        Assert.Equal(TaskStatus.RanToCompletion, rounds.Worker.ExecuteTask.Status);
    }

    [Theory]
    [MemberData(nameof(Workers))]
    public async Task A_stop_in_the_middle_of_a_round_ends_it_quietly(string name)
    {
        using var stopping = new ManualResetEventSlim();
        using var rounds = new Rounds(name, _ =>
        {
            stopping.Wait(Longest, Ct);
            throw new OperationCanceledException();
        });

        await rounds.Worker.StartAsync(Ct);
        await rounds.ReachedAsync(1);
        // It has been told by the time this gives back its task.
        var stopped = rounds.Worker.StopAsync(Ct);
        stopping.Set();
        await stopped.WaitAsync(Longest, Ct);

        Assert.Equal(TaskStatus.RanToCompletion, rounds.Worker.ExecuteTask!.Status);
        Assert.Equal(1, rounds.Count);
        Assert.Empty(rounds.Said);
    }

    /// <summary>A worker whose rounds go as they're told: each begins with a scope of its own, which is where it goes wrong.</summary>
    private sealed class Rounds : IServiceProvider, IServiceScopeFactory, ILoggerProvider, ILogger, IDisposable
    {
        private readonly ServiceProvider all;
        private readonly Action<int> round;
        private int count;

        public Rounds(string worker, Action<int> round)
        {
            this.round = round;
            all = new ServiceCollection().AddLogging(l => l.AddProvider(this)).AddSingleton<TimeProvider>(new Hurried()).AddSingleton<ISettings>(new Chosen())
                .AddSingleton(new FeedRounds(null!, null!, null!, null!, null!, TimeProvider.System, null!, null!)).BuildServiceProvider();
            Worker = (BackgroundService)ActivatorUtilities.CreateInstance(this, typeof(ProsperaModule).Assembly.GetType(worker, throwOnError: true)!);
        }

        public BackgroundService Worker { get; }
        public int Count => Volatile.Read(ref count);
        public ConcurrentQueue<string> Said { get; } = new();

        public async Task ReachedAsync(int rounds)
        {
            var until = DateTime.UtcNow + Longest;
            while (Count < rounds && DateTime.UtcNow < until && !Worker.ExecuteTask!.IsCompleted) await Task.Delay(5, Ct);
            Assert.True(Count >= rounds, $"It had {Count} rounds, and is {Worker.ExecuteTask!.Status}.");
        }

        public object? GetService(Type serviceType) => serviceType == typeof(IServiceProvider) || serviceType == typeof(IServiceScopeFactory) ? this : all.GetService(serviceType);

        public IServiceScope CreateScope()
        {
            round(Interlocked.Increment(ref count));
            throw new InvalidOperationException("No round gets this far.");
        }

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Said.Enqueue($"{formatter(state, exception)} {exception}");

        // The logging has this as one of its own, and puts it away as well.
        private bool isDisposed;
        public void Dispose()
        {
            if (isDisposed) return;
            isDisposed = true;
            Worker.Dispose();
            all.Dispose();
        }
    }

    /// <summary>Every wait is over in a moment.</summary>
    private sealed class Hurried : TimeProvider
    {
        private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(5);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, Moment, Moment);
    }
}
