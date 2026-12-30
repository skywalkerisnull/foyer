using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Foyer.Host.Assistants;
using Foyer.Host.Infrastructure;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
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
        builder.Logging.ClearProviders().AddProvider(heard).SetMinimumLevel(LogLevel.Trace);
        QuietFailures.Use(builder.Services);
        builder.Services.AddSingleton<ISettings>(new Chosen());
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<Tools>()
            .WithRequestFilters(f => f.AddCallToolFilter(next => McpSetup.Explained((context, ct) =>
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
        Assert.Equal("Warning The tool unreadable met something it couldn't read (JsonException).\n", Assert.Single(heard.All, l => l.Contains(nameof(JsonException), StringComparison.Ordinal)));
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
        Assert.Contains(heard.All, l => l.StartsWith("Error", StringComparison.Ordinal) && l.Contains(nameof(ArgumentException), StringComparison.Ordinal));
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

    private sealed class Listener : ILoggerProvider, ILogger
    {
        private readonly List<string> said = [];
        public IReadOnlyList<string> All { get { lock (said) return [.. said]; } }
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (said) said.Add($"{logLevel} {formatter(state, exception)}\n{exception}");
        }
    }
}
