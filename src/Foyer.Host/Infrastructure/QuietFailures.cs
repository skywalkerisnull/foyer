using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// Failures are logged by type and place, never by what they say: a message can hold an amount, a name or a line of someone's bank
/// file, and one container's logs are every part's. It holds for every logger, whoever writes and wherever it goes. So does what's left out
/// of the assistants' library (<see cref="LeastOf"/>): a filter's rule would lose to one in the files for a longer name or for one place logs go.
/// </summary>
internal sealed class QuietFailures(LoggerFactory inner) : ILoggerFactory
{
    private readonly ConcurrentDictionary<string, ILogger> loggers = new(StringComparer.Ordinal);

    public static void Use(IServiceCollection services) =>
        services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(sp => new QuietFailures(ActivatorUtilities.CreateInstance<LoggerFactory>(sp))));

    public ILogger CreateLogger(string categoryName) => loggers.GetOrAdd(categoryName, name => new Quiet(inner.CreateLogger(name), LeastOf(name)));
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);
    public void Dispose() => inner.Dispose();

    /// <summary>
    /// The least that's written of a logger's, whatever the files and the settings say. The library that answers assistants repeats what they sent
    /// up to its warnings: the name of a tool or a method there isn't, or what an assistant calls itself. Of its errors only the server's are kept, which name
    /// the tool that failed and nothing else; one of the connection's gives the number of the call, which can be any words. A name there's no tool of never
    /// gets that far, as <see cref="Assistants.AssistantCalls"/> turns it away as expected.
    /// </summary>
    internal static LogLevel LeastOf(string category) => category switch
    {
        "ModelContextProtocol.Server.McpServer" => LogLevel.Error,
        _ when category.StartsWith("ModelContextProtocol", StringComparison.Ordinal) => LogLevel.Critical,
        _ => LogLevel.Trace,
    };

    private sealed class Quiet(ILogger inner, LogLevel least) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => logLevel >= least && inner.IsEnabled(logLevel);

        // The words are made without it: a formatter may repeat what it says.
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            // Each line by itself, so that it's there whatever began the work: a request, a job or what goes on after either.
            using var _ = CurrentHome.IdOrNone is { } home ? inner.BeginScope(new OfHome(home)) : null;
            if (exception is null) inner.Log(logLevel, eventId, state, null, formatter);
            // Some, like Entity Framework, have already put it in what they log.
            else if (Repeats(state, formatter(state, null), exception)) inner.Log(logLevel, eventId, "It failed. What was logged repeated the failure, so it's left out.", new Failure(exception), (s, _) => s);
            else inner.Log(logLevel, eventId, state, new Failure(exception), (s, _) => formatter(s, null));
        }
    }

    /// <summary>Which home a line is about, by its id and nothing else: a log that's sent somewhere has it as a value, and one on a console when it's told to show what goes with each line.</summary>
    internal sealed class OfHome(Guid home) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        private readonly KeyValuePair<string, object?> says = new(Telemetry.HomeTag, home.ToString());
        public int Count => 1;
        public KeyValuePair<string, object?> this[int index] => index == 0 ? says : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() { yield return says; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public override string ToString() => $"{says.Key}:{says.Value}";
    }

    private static bool Repeats<TState>(TState state, string text, Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e.Message is not { Length: > 0 } said) continue;
            if (text.Contains(said, StringComparison.Ordinal)) return true;
            if (state is IEnumerable<KeyValuePair<string, object?>> values && values.Any(v => v.Value?.ToString()?.Contains(said, StringComparison.Ordinal) == true)) return true;
        }

        return false;
    }

    /// <summary>What failed and where, and the same for what caused it.</summary>
    internal sealed class Failure(Exception of) : Exception(of.GetType().FullName, of.InnerException is { } cause ? new Failure(cause) : null)
    {
        public override string? StackTrace => of.StackTrace;
        public override string ToString() => $"{Message}{(InnerException is null ? "" : $"{Environment.NewLine} ---> {InnerException}")}{Environment.NewLine}{StackTrace}";
    }
}
