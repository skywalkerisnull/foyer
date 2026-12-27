using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer.Tests;

public sealed class GoneAwayTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Leaving_before_the_answer_is_not_logged_as_a_failure_and_a_failure_is()
    {
        var heard = new Listener();
        await using var foyer = await Arrangement.StartAsync(services, false, null, null, s => s.AddSingleton<ILoggerProvider>(heard));
        using var api = await foyer.ApiAsync("parent");
        const string calendar = "/v1/calendar?first_day=2026-12-28&last_day=2026-12-29";
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(calendar, Ct)).StatusCode);
        heard.Errors.Clear();

        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await using (var holding = await db.OpenConnectionAsync(Ct))
        {
            await using var held = await holding.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("LOCK TABLE home.calendar_events", holding, held)) await hold.ExecuteNonQueryAsync(Ct);
            using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var asked = api.GetAsync(calendar, leaving.Token);
            await UntilAsync(1);
            await leaving.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
            // It has stopped waiting, so it has said whatever it was going to.
            await UntilAsync(0);
            await Task.Delay(300, Ct);
        }

        Assert.Empty(heard.Errors);

        await using (var gone = db.CreateCommand("ALTER TABLE home.calendar_events RENAME TO away")) await gone.ExecuteNonQueryAsync(Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, (await api.GetAsync(calendar, Ct)).StatusCode);
        Assert.Contains(heard.Errors, e => e.Contains("ListCalendarEntries", StringComparison.Ordinal));

        async Task UntilAsync(int waiting)
        {
            for (var tries = 0; ; tries++)
            {
                await using var count = db.CreateCommand("SELECT count(*)::int FROM pg_locks WHERE NOT granted AND relation = 'home.calendar_events'::regclass AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");
                if ((int)(await count.ExecuteScalarAsync(Ct))! == waiting) return;
                Assert.True(tries < 200, $"There were never {waiting} waiting.");
                await Task.Delay(50, Ct);
            }
        }
    }

    private sealed class Listener : ILoggerProvider, ILogger
    {
        public ConcurrentBag<string> Errors { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Errors.Add(formatter(state, exception) + " " + exception?.GetType().Name + " " + exception?.Message);
        }
    }
}
