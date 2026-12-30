using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Foyer.Host.Assistants;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Foyer.UnitTests;

/// <summary>What an assistant sends that can't be read, or is too long, asked of the same server with the same filter and limit, on this machine alone.</summary>
public sealed class McpRequestTests : IAsyncLifetime
{
    private const string Word = "ZQTYPED";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly Listener heard = new();
    private readonly HttpClient http = new();
    private WebApplication app = null!;

    [McpServerToolType]
    private sealed class Tools
    {
        [McpServerTool(Name = "count"), Description("How long the text is.")]
        public static string Count(string text, int times = 1) => $"{text.Length * times} letters";

        [McpServerTool(Name = "unreadable"), Description("Gets an answer it can't read.")]
        public static string Unreadable(string text) => throw new JsonException($"'{text}' is no number");

        [McpServerTool(Name = "mistaken"), Description("Has a mistake in it.")]
        public static string Mistaken(string text) => throw new ArgumentException($"{text} was no good", nameof(text));
    }

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        // All there is, asked for in every way there is: what's left out has to be left out whatever is asked.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [LogLevels.InFiles] = "Trace",
            ["Logging:LogLevel:ModelContextProtocol"] = "Trace",
            ["Logging:LogLevel:ModelContextProtocol.Server.McpServer"] = "Trace",
            ["Logging:Listener:LogLevel:Default"] = "Trace",
            ["Logging:Listener:LogLevel:ModelContextProtocol.Server"] = "Trace",
        });
        builder.Logging.ClearProviders().AddConfiguration(builder.Configuration.GetSection("Logging")).AddProvider(heard);
        QuietFailures.Use(builder.Services);
        LogLevels.Use(builder.Services);
        builder.Services.AddSingleton<ISettings>(new Chosen().With(ServerSettings.LogLevel, "Trace"));
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<Tools>()
            .WithRequestFilters(f => f.AddCallToolFilter(next => McpSetup.Explained((context, ct) =>
                // What no tool here answers goes the way it does in Foyer, which turns it away before it asks who's calling.
                context.MatchedPrimitive is null ? new(new AssistantCalls(new ToolSet([]), null!, null!, null!, TimeProvider.System, null!).CallAsync(context, ct)) :
                McpSetup.LeavesOut(context.MatchedPrimitive is McpServerTool t ? t.ProtocolTool : null!, context.Params!.Arguments ?? new Dictionary<string, JsonElement>())
                    ? throw new ModelContextProtocol.McpException(McpSetup.CantRead) : next(context, ct))));
        app = builder.Build();
        // As in Foyer, where what nothing has caught is logged as a failure.
        app.UseExceptionHandler("/error/500");
        app.UseRouting();
        app.Use((context, next) =>
        {
            context.User = new(new System.Security.Claims.ClaimsIdentity("test"));
            return next(context);
        });
        app.UseTooBig();
        app.MapMcp(McpSetup.Path).WithMetadata(new RequestSizeLimitAttribute(McpSetup.LargestRequest));
        await app.StartAsync(Ct);
        http.BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.DisposeAsync();
    }

    private static string Call(string tool, string arguments) => $$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}""";

    private async Task<(HttpStatusCode Status, string Said)> SendAsync(string body, bool chunked = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, McpSetup.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.TransferEncodingChunked = chunked;
        using var answer = await http.SendAsync(request, Ct);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A call of exactly so many bytes.</summary>
    private static string Sized(int bytes)
    {
        var empty = Call("count", $$"""{"text":"{{Word}}"}""");
        return empty.Replace(Word, Word + new string('a', bytes - empty.Length), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"text":"a","times":"ZQTYPED"}""")]
    [InlineData("""{"text":["ZQTYPED"]}""")]
    [InlineData("""{"txet":"ZQTYPED"}""")]
    [InlineData("{}")]
    public async Task Arguments_that_cant_be_read_are_said_without_quoting_them(string arguments)
    {
        var (status, said) = await SendAsync(Call("count", arguments));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("The arguments can\\u0027t be read. Check them against the tool\\u0027s description.", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Word, said, StringComparison.Ordinal);
        Assert.DoesNotContain(heard.All, l => l.Contains(Word, StringComparison.Ordinal));
    }

    [Fact]
    public void What_an_exception_says_of_what_was_sent_isnt_passed_on()
    {
        Assert.Equal(McpSetup.CantRead, McpSetup.Explain(new JsonException($"'{Word}' is no number")));
        Assert.Null(McpSetup.Explain(new ArgumentException(Word)));
        Assert.Null(McpSetup.Explain(new KeyNotFoundException(Word)));
    }

    /// <summary>It may be ours to mend, which nobody would know if it were only said to the assistant.</summary>
    [Fact]
    public async Task Something_a_tool_couldnt_read_is_logged_once_by_its_kind_alone()
    {
        var (_, said) = await SendAsync(Call("unreadable", $$"""{"text":"{{Word}}"}"""));

        Assert.Contains("be read", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Word, said, StringComparison.Ordinal);
        Assert.Equal("Warning Foyer.Host.Assistants.McpSetup: The tool unreadable met something it couldn't read (JsonException).\n", Assert.Single(heard.All, l => l.Contains(nameof(JsonException), StringComparison.Ordinal)));
        Assert.DoesNotContain(heard.All, l => l.Contains(Word, StringComparison.Ordinal));
    }

    /// <summary>It's ours to mend, so it mustn't look like something the assistant sent.</summary>
    [Fact]
    public async Task A_mistake_inside_a_tool_stays_unexpected_and_is_logged()
    {
        var (_, said) = await SendAsync(Call("mistaken", $$"""{"text":"{{Word}}"}"""));

        Assert.Contains("An error occurred", said, StringComparison.Ordinal);
        Assert.DoesNotContain("be read", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Word, said, StringComparison.Ordinal);
        // Which tool, what kind and where in it.
        var logged = Assert.Single(heard.All, l => l.StartsWith("Error", StringComparison.Ordinal));
        Assert.StartsWith("Error ModelContextProtocol.Server.McpServer: \"mistaken\" threw an unhandled exception.\nSystem.ArgumentException", logged, StringComparison.Ordinal);
        Assert.Contains($"{nameof(Tools)}.{nameof(Tools.Mistaken)}(", logged, StringComparison.Ordinal);
        Assert.DoesNotContain(heard.All, l => l.Contains(Word, StringComparison.Ordinal));
    }

    /// <summary>In pieces, without saying how long it is, the marks between the pieces count too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_request_just_under_the_limit_is_answered_and_one_just_over_isnt(bool chunked)
    {
        var (status, said) = await SendAsync(Sized(McpSetup.LargestRequest - (chunked ? 4096 : 0)), chunked);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("letters", said, StringComparison.Ordinal);

        (status, said) = await SendAsync(Sized(McpSetup.LargestRequest + 1), chunked);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.DoesNotContain(Word, said, StringComparison.Ordinal);
        Assert.Equal([], heard.All.Where(l => l.Contains(Word, StringComparison.Ordinal) || l.StartsWith("Error", StringComparison.Ordinal)));
        // The next one is as before.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Call("count", """{"text":"a"}"""), chunked)).Status);
    }

    /// <summary>The name of a tool or a method there isn't can be any words at all, and so can a call's number and what an assistant calls itself.</summary>
    [Theory]
    [InlineData("tools/call", """{"name":"ZQTYPED","arguments":{}}""", "Unknown tool")]
    [InlineData("tools/call", """{"name":"use_tool","arguments":{"name":"ZQTYPED","arguments":{"text":"ZQTYPED"}}}""", "Unknown tool")]
    [InlineData("ZQTYPED/list", "{}", "is not available")]
    [InlineData("prompts/get", """{"name":"ZQTYPED"}""", "is not available")]
    [InlineData("resources/read", """{"uri":"foyer://ZQTYPED"}""", "is not available")]
    [InlineData("initialize", """{"protocolVersion":"ZQTYPED","capabilities":{},"clientInfo":{"name":"ZQTYPED","version":"ZQTYPED"}}""", "is not available")]
    public async Task Names_there_are_none_of_arent_logged_at_any_level(string method, string sent, string answer)
    {
        var (status, said) = await SendAsync($$"""{"jsonrpc":"2.0","id":"ZQTYPED","method":"{{method}}","params":{{sent}}}""");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(answer, said, StringComparison.Ordinal);
        // The rest is there, down to the finest, so it isn't that nothing was listening.
        Assert.Contains(heard.All, l => l.StartsWith("Trace", StringComparison.Ordinal) || l.StartsWith("Debug", StringComparison.Ordinal));
        Assert.DoesNotContain(heard.All, l => l.Contains(Word, StringComparison.Ordinal) || l.Contains(" ModelContextProtocol", StringComparison.Ordinal));
    }

    /// <summary>An answer to a call Foyer never made has no name but its number.</summary>
    [Fact]
    public async Task An_answer_nobody_asked_for_isnt_logged()
    {
        await SendAsync("""{"jsonrpc":"2.0","id":"ZQTYPED","result":{}}""");
        Assert.DoesNotContain(heard.All, l => l.Contains(Word, StringComparison.Ordinal));
    }

    [ProviderAlias("Listener")]
    private sealed class Listener : ILoggerProvider
    {
        private readonly List<string> said = [];
        public IReadOnlyList<string> All { get { lock (said) return [.. said]; } }
        public ILogger CreateLogger(string categoryName) => new Named(this, categoryName);
        public void Dispose() { }

        private sealed class Named(Listener listener, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (listener.said) listener.said.Add($"{logLevel} {category}: {formatter(state, exception)}\n{exception}");
            }
        }
    }
}
