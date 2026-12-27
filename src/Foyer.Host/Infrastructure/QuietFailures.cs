using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// Failures are logged by type and place, never by what they say: a message can hold an amount, a name or a line of someone's bank
/// file, and one container's logs are every part's. It holds for every logger, whoever writes and wherever it goes.
/// </summary>
internal sealed class QuietFailures(LoggerFactory inner) : ILoggerFactory
{
    private readonly ConcurrentDictionary<string, ILogger> loggers = new(StringComparer.Ordinal);

    public static void Use(IServiceCollection services) =>
        services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(sp => new QuietFailures(ActivatorUtilities.CreateInstance<LoggerFactory>(sp))));

    public ILogger CreateLogger(string categoryName) => loggers.GetOrAdd(categoryName, name => new Quiet(inner.CreateLogger(name)));
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);
    public void Dispose() => inner.Dispose();

    private sealed class Quiet(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        // The words are made without it: a formatter may repeat what it says.
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is null) inner.Log(logLevel, eventId, state, null, formatter);
            // Some, like Entity Framework, have already put it in what they log.
            else if (Repeats(state, formatter(state, null), exception)) inner.Log(logLevel, eventId, "It failed. What was logged repeated the failure, so it's left out.", new Failure(exception), (s, _) => s);
            else inner.Log(logLevel, eventId, state, new Failure(exception), (s, _) => formatter(s, null));
        }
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
