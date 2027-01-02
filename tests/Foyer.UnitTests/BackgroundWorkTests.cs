using System.Collections.Concurrent;
using Foyer.Host;
using Foyer.Host.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

/// <summary>What Foyer does in the background: told to stop it just ends, and what goes wrong is still said.</summary>
public sealed class BackgroundWorkTests
{
    private static readonly IModule[] Parts = [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()];

    /// <summary>Every part's, as Foyer itself makes them, with a database that never answers.</summary>
    [Fact]
    public async Task Every_worker_ends_without_a_failure_when_its_told_to_stop()
    {
        // Feeding's own reader of the room sensors isn't used in Foyer, which has RoomReadings.
        var ours = Parts.Select(p => p.GetType().Assembly).Append(typeof(FoyerApp).Assembly).Append(typeof(global::Feeding.Services.ChangeSignal).Assembly)
            .SelectMany(a => a.GetTypes()).Where(t => t.IsSubclassOf(typeof(BackgroundService)) && t.Name != "EcowittCaptureService").ToHashSet();
        var heard = new Listener();
        await using var app = FoyerApp.Create(["--environment=Testing", "--Auth:Authority=http://localhost:1/foyer", "--ConnectionStrings:foyer=Host=127.0.0.1;Port=1;Timeout=2"], Parts,
            services => services.AddLogging(b => b.ClearProviders().AddProvider(heard)));
        var workers = app.Services.GetServices<IHostedService>().OfType<BackgroundService>().Where(w => ours.Contains(w.GetType())).ToList();

        foreach (var worker in workers) await worker.StartAsync(TestContext.Current.CancellationToken);
        HasStarted(app);
        // Those that look as soon as they start have found no database, and wait for their next turn.
        var looksAtOnce = new[] { "Heartbeat", "DueLoop", "FeedWorker", "KeptCopyCleaner", "ImportDraftCleaner", "ImportLinker", "AssistantCallCleaner", "SentFormCleaner" };
        for (var i = 0; i < 200 && !looksAtOnce.All(heard.Has); i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        await Task.WhenAll(workers.Select(w => w.StopAsync(TestContext.Current.CancellationToken)));

        Assert.All(looksAtOnce, name => Assert.True(heard.Has(name), $"{name} didn't say that it failed."));
        Assert.Empty(workers.Where(w => w.ExecuteTask?.Status != TaskStatus.RanToCompletion).Select(w => $"{w.GetType().Name}: {w.ExecuteTask?.Status}"));
        Assert.Equal(ours.Select(t => t.Name).Order(), workers.Select(w => w.GetType().Name).Order());
    }

    /// <summary>Something that gave up waiting looks like a stop. Taken for one, it ended the worker for good, and nothing said so.</summary>
    [Fact]
    public async Task A_look_that_gave_up_waiting_is_said_and_tried_again()
    {
        var (heard, tries) = (new Listener(), 0);
        await using var app = FoyerApp.Create(["--environment=Testing", "--Auth:Authority=http://localhost:1/foyer", "--ConnectionStrings:foyer=Host=127.0.0.1;Port=1;Timeout=2"], [], services =>
        {
            services.AddLogging(b => b.ClearProviders().AddProvider(heard));
            services.AddSingleton<TimeProvider>(new Hurried());
            services.AddScoped<HomeDbContext>(_ =>
            {
                Interlocked.Increment(ref tries);
                throw new TaskCanceledException();
            });
        });
        var loop = app.Services.GetServices<IHostedService>().OfType<Foyer.Host.Due.DueLoop>().Single();

        await loop.StartAsync(TestContext.Current.CancellationToken);
        // While Foyer is still starting it makes nothing that may ask Foyer itself.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(0, tries);
        HasStarted(app);
        for (var i = 0; i < 100 && tries < 3; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        await loop.StopAsync(TestContext.Current.CancellationToken);

        Assert.InRange(tries, 3, int.MaxValue);
        // Once, and not at every try while the database is away.
        Assert.Equal(1, heard.Times("DueLoop"));
    }

    /// <summary>Work that's due goes in <see cref="IDueWork"/>, which asks nothing while nothing's due (ADR-0030). These are what there was before it, and what has to go on by itself: brought down as each part's moves over.</summary>
    [Fact]
    public void Nothing_new_looks_by_itself_every_so_often()
    {
        string[] stay = ["DueLoop", "Heartbeat", "SettingsWatch", "ChangeSignal", "CookSignal", "MemorySignal", "ValkeyWatch", "CameraSource", "CameraWatchers"],
            until = ["NotificationWorker", "CookHelpTidy", "NoticeWorker", "ReminderWorker", "RoomReadings", "EcowittCaptureService", "BillReminderWorker", "FeedWorker", "ImportDraftCleaner", "ImportLinker", "AssistantCallCleaner", "SentFormCleaner", "KeptCopyCleaner"];
        var there = Parts.Select(p => p.GetType().Assembly).Append(typeof(FoyerApp).Assembly).Append(typeof(global::Feeding.Services.ChangeSignal).Assembly).Distinct().SelectMany(a => a.GetTypes()).Where(t => t.IsSubclassOf(typeof(BackgroundService))).Select(t => t.Name);
        Assert.Equal(stay.Concat(until).Order(StringComparer.Ordinal), there.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Stopping_isnt_a_failure()
    {
        using var stop = new CancellationTokenSource();
        var work = BackgroundWork.UntilStoppedAsync(Task.Delay(Timeout.Infinite, stop.Token), stop.Token);

        await stop.CancelAsync();

        await work;
    }

    [Fact]
    public async Task A_failure_is_one_whether_its_being_stopped_or_not()
    {
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => BackgroundWork.UntilStoppedAsync(Task.FromException(new InvalidOperationException()), stopped.Token));
        // Something that gave up waiting, such as a page that never answered.
        await Assert.ThrowsAsync<TaskCanceledException>(() => BackgroundWork.UntilStoppedAsync(Task.FromException(new TaskCanceledException()), CancellationToken.None));
    }

    /// <summary>As the host says once it answers: here only the workers are started.</summary>
    private static void HasStarted(Microsoft.AspNetCore.Builder.WebApplication app) => ((Microsoft.Extensions.Hosting.Internal.ApplicationLifetime)app.Lifetime).NotifyStarted();

    /// <summary>Every wait is over in a moment.</summary>
    private sealed class Hurried : TimeProvider
    {
        private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(5);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, Moment, Moment);
    }

    private sealed class Listener : ILoggerProvider
    {
        private readonly ConcurrentDictionary<string, int> said = new();
        public bool Has(string worker) => Times(worker) > 0;
        public int Times(string worker) => said.GetValueOrDefault(worker);
        public ILogger CreateLogger(string categoryName) => new Of(said, categoryName.Split('.')[^1]);
        public void Dispose() { }

        private sealed class Of(ConcurrentDictionary<string, int> said, string name) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel)) said.AddOrUpdate(name, 1, (_, n) => n + 1);
            }
        }
    }
}
