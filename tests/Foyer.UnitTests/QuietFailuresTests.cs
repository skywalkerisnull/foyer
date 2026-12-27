using Foyer.Host.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

public sealed class QuietFailuresTests
{
    [Fact]
    public void A_failure_is_logged_by_type_and_place_and_never_by_what_it_says()
    {
        var heard = new Listener();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(heard));
        QuietFailures.Use(services);
        using var provider = services.BuildServiceProvider();

        try
        {
            throw new InvalidOperationException("Sam owes $412.80", new FormatException("line 3: SAM SMITH"));
        }
        catch (InvalidOperationException e)
        {
            provider.GetRequiredService<ILogger<QuietFailuresTests>>().Log(LogLevel.Error, default, "state", e, (_, x) => "It failed. " + x?.Message);
        }

        var said = Assert.Single(heard.Said);
        Assert.StartsWith("It failed.", said, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", said, StringComparison.Ordinal);
        Assert.Contains("System.FormatException", said, StringComparison.Ordinal);
        Assert.Contains(nameof(A_failure_is_logged_by_type_and_place_and_never_by_what_it_says), said, StringComparison.Ordinal);
        Assert.DoesNotContain("412", said, StringComparison.Ordinal);
        Assert.DoesNotContain("SMITH", said, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void One_already_written_into_the_line_is_left_out_too()
    {
        var heard = new Listener();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(heard));
        QuietFailures.Use(services);
        using var provider = services.BuildServiceProvider();
        var failure = new InvalidOperationException("The save failed.", new FormatException("line 3: SAM SMITH"));

        // As Entity Framework does.
        provider.GetRequiredService<ILogger<QuietFailuresTests>>().LogError(failure, "An error occurred for '{Context}'. {Error}", "Home", failure.ToString());

        var said = Assert.Single(heard.Said);
        Assert.Contains("System.FormatException", said, StringComparison.Ordinal);
        Assert.DoesNotContain("SMITH", said, StringComparison.Ordinal);
    }

    private sealed class Listener : ILoggerProvider, ILogger
    {
        public List<string> Said { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Said.Add($"{formatter(state, exception)}\n{exception}\n{exception?.Message}");
    }
}
