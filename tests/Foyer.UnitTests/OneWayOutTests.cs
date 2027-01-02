using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Foyer.UnitTests;

/// <summary>Everything that goes out of Foyer goes one way, for a home that's known, and nothing of that home but what it asked with goes along (docs/design/homes-apart.md).</summary>
public sealed partial class OneWayOutTests
{
    private static readonly Guid Maple = Guid.Parse("0199e000-0000-7000-8000-00000000000a"), Birch = Guid.Parse("0199e000-0000-7000-8000-00000000000b");

    /// <summary>What makes a client, a socket or a library's own in another way than asking IHttpClientFactory, and why that's all right.</summary>
    private static readonly Dictionary<string, string> Makes = new()
    {
        ["Foyer.Host/Connections/HomeAssistantLink.cs"] = "where its named client connects, which is behind WayOut",
        ["Foyer.Shared/HomeAddress.cs"] = "where named clients connect, which are behind WayOut",
        ["Foyer.Shared/SafeHttp.cs"] = "where named clients connect, which are behind WayOut",
        ["Foyer.Host/Files/S3Store.cs"] = "the library's client, given WayOut",
        ["Foyer.Host/Files/AzureStore.cs"] = "the library's options, given WayOut",
        ["Foyer.Host/Files/ChosenStore.cs"] = "the library's client, with those options",
        ["Foyer.Host/Parts/PartRoutes.cs"] = "passes a request on to our own part: AsItCame says the home, and fails without one",
        ["Foyer.Host/Services/ServiceTries.cs"] = "whether a camera answers, which isn't HTTP: it asks WayOut.Home first",
    };

    [Fact]
    public void Nothing_makes_a_way_out_of_its_own()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        var src = Path.Combine(at.FullName, "src");
        Assert.Equal(Makes.Keys.Order(StringComparer.Ordinal), Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/')).Where(f => !f.Split('/').Any(d => d is "obj" or "bin") && Making().IsMatch(File.ReadAllText(Path.Combine(src, f)))).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("new HttpClient()"), InlineData("using HttpClient http = new(handler);"), InlineData("new TcpClient(host, 25)"), InlineData("new ClientWebSocket()"), InlineData("new AmazonSimpleEmailServiceV2Client(key)")]
    [InlineData("new SmtpClient()"), InlineData("new MailKit.Net.Smtp.SmtpClient()"), InlineData("WebRequest.Create(a)"), InlineData("GrpcChannel.ForAddress(a)"), InlineData("new ServiceBusClient(a)"), InlineData("new EmailClient(a)"), InlineData("new UdpClient()")]
    public void Another_way_would_be_seen(string made) => Assert.Matches(Making(), made);

    /// <summary>Foyer as it is, with every part there is.</summary>
    internal static WebApplication Whole(Action<IServiceCollection>? instead = null, params string[] also) => Host.FoyerApp.Create([.. also, "--environment=Testing", "--Auth:Authority=https://sign-in.example/foyer", "--ConnectionStrings:foyer=Host=unused", "--Logging:LogLevel:Default=None", "--Lumen:LiteLlm:BaseUrl=http://localhost:1/", "--Lumen:LiteLlm:ApiKey=made-up", "--Lumen:LiteLlm:DefaultModel=made-up"],
            [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()], instead);

    /// <summary>The real app with its real parts: whoever registered a client, and however.</summary>
    [Fact]
    public async Task Every_client_there_is_goes_by_it_and_keeps_no_cookies()
    {
        var registered = new List<string>();
        await using var app = Whole(s => registered.AddRange(s.Select(d => d.ImplementationInstance).OfType<ConfigureNamedOptions<HttpClientFactoryOptions>>().Select(o => o.Name).OfType<string>()));
        var names = registered.Distinct().ToList();
        Assert.Contains("IPushTransport", names);
        Assert.Contains("RecipeImporter", names);
        Assert.Contains("lumen-gateway", names);
        Assert.True(names.Count >= 20, string.Join(", ", names));
        foreach (var name in names)
        {
            var chain = new List<HttpMessageHandler>();
            for (var h = app.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name); h is not null; h = (h as DelegatingHandler)?.InnerHandler!) chain.Add(h);
            // The library's own logging may come after it, and nothing else.
            Assert.True(chain.Skip(1 + chain.FindIndex(h => h is WayOut)).SkipLast(1).All(h => h.GetType().Name.Contains("Logging", StringComparison.Ordinal)) && chain.Any(h => h is WayOut), $"{name} goes out another way: {string.Join(" > ", chain.Select(c => c.GetType().Name))}");
            Assert.False(chain[^1] is SocketsHttpHandler { UseCookies: true } or HttpClientHandler { UseCookies: true }, $"{name} keeps cookies for whoever asks next");
        }

        foreach (var oidc in new[] { app.Services.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>>().Get("OpenIdConnect").BackchannelHttpHandler,
            app.Services.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>>().Get("Bearer").BackchannelHttpHandler }) Assert.IsType<WayOut>(oidc);
    }

    [Fact]
    public async Task Without_a_home_nothing_is_sent_unless_its_the_installations_own()
    {
        await using var there = await Server.StartAsync();
        using var clients = Clients();
        using var nobody = CurrentHome.None();
        Assert.Contains("for no home", (await Assert.ThrowsAsync<InvalidOperationException>(() => AskAsync(clients, there.At, "a"))).Message, StringComparison.Ordinal);
        Assert.Empty(there.Heard);
        using (InstallationsOwn.Call("a made-up reason")) Assert.Equal("a", (await AskAsync(clients, there.At, "a")).Key);
        // It ends with what it was said for.
        await Assert.ThrowsAsync<InvalidOperationException>(() => AskAsync(clients, there.At, "a"));
        using (InstallationsOwn.Call("a made-up reason"))
        using (CurrentHome.Be(Maple)) Assert.Null(InstallationsOwn.Reason);
        Assert.Throws<ArgumentException>(() => InstallationsOwn.Call(" "));
    }

    /// <summary>One client, one server and two homes, many at once, where the server remembers by cookie and sends each on once: what each gets is its own.</summary>
    [Fact]
    public async Task Two_homes_with_two_keys_never_get_each_others_answer()
    {
        await using var there = await Server.StartAsync();
        using var clients = Clients();
        await Parallel.ForEachAsync(Enumerable.Range(0, 400), new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = TestContext.Current.CancellationToken }, async (n, _) =>
        {
            var (home, key) = n % 2 == 0 ? (Maple, "maple-key") : (Birch, "birch-key");
            using var at = CurrentHome.Be(home);
            var (said, cookie) = await AskAsync(clients, new(there.At, "sends-on"), key);
            Assert.Equal((key, key), (said, cookie));
        });
        // A first call never brings a cookie of a call before it.
        Assert.DoesNotContain(there.Heard, h => h.Path == "/sends-on" && h.Cookie.Length > 0);
        Assert.DoesNotContain(there.Heard, h => h.All.Contains(Maple.ToString("N")[^12..], StringComparison.OrdinalIgnoreCase) || h.All.Contains(Birch.ToString("N")[^12..], StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Which_home_it_is_goes_to_our_own_containers_and_nobody_else()
    {
        await using var there = await Server.StartAsync();
        using var home = CurrentHome.Be(Maple);
        using (var clients = Clients())
        {
            foreach (var wrong in new Action<HttpRequestMessage>[]
            {
                r => r.Headers.Add(OwnCall.Header, "a word"), r => r.Headers.Add(AssistantCall.Header, "a word"), r => r.Headers.Add("X-Of", $"home {Maple:N}"), r => r.RequestUri = new(there.At, $"?for={Maple}"),
                r => { r.Content = new StringContent(""); r.Content.Headers.Add("X-Of", Maple.ToString("D").ToUpperInvariant()); },
            }) Assert.Contains("out of Foyer", (await Assert.ThrowsAsync<InvalidOperationException>(() => AskAsync(clients, there.At, "a", wrong))).Message, StringComparison.Ordinal);
        }

        Assert.Empty(there.Heard);
        // The same to where Foyer answers itself is how it's told.
        using var own = Clients(there.At);
        await AskAsync(own, there.At, "a", r => r.Headers.Add(OwnCall.Header, "a word"));
        Assert.Single(there.Heard);
    }

    /// <summary>As .NET follows one, whose own following is turned off with its cookies.</summary>
    [Fact]
    public async Task A_redirect_is_followed_without_what_was_posted_or_the_key()
    {
        await using var there = await Server.StartAsync();
        using var clients = Clients();
        using var home = CurrentHome.Be(Maple);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(there.At, "see-other")) { Content = new StringContent("words"), Headers = { { "Authorization", "Bearer secret" } } };
        using var answer = await clients.GetRequiredService<IHttpClientFactory>().CreateClient("outside").SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal("/", answer.RequestMessage!.RequestUri!.AbsolutePath);
        var last = there.Heard.Last();
        Assert.Equal(("GET", ""), (last.Method, last.Body));
        Assert.DoesNotContain("secret", last.All, StringComparison.Ordinal);
        // And not for ever.
        using var round = await clients.GetRequiredService<IHttpClientFactory>().CreateClient("outside").GetAsync(new Uri(there.At, "round"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Found, round.StatusCode);
        Assert.Equal(6, there.Heard.Count(h => h.Path == "/round"));
    }

    [Fact]
    public void A_line_in_the_log_and_a_trace_say_which_home_by_its_id()
    {
        var heard = new Lines();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(heard));
        QuietFailures.Use(services);
        using var provider = services.BuildServiceProvider();
        var log = provider.GetRequiredService<ILogger<OneWayOutTests>>();
        using (CurrentHome.None()) log.LogWarning("nobody's");
        using (CurrentHome.Be(Maple)) log.LogWarning("maple's");
        Assert.Equal([("nobody's", ""), ("maple's", "foyer.home:" + Maple)], heard.All);

        using var processor = new SaysTheHomeInTraces();
        using var activity = new Activity("made-up");
        using (CurrentHome.Be(Birch)) processor.OnStart(activity);
        Assert.Equal(Birch.ToString(), activity.GetTagItem(Telemetry.HomeTag));
    }

    private static ServiceProvider Clients(Uri? self = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Self:BaseUrl", self?.ToString() ?? "http://192.0.2.9:8080/")]).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(new ModuleSet([], configuration));
        services.AddSingleton<ISettings>(new Chosen()).AddSingleton(TimeProvider.System).AddSingleton<FetchedToday>();
        services.AddSingleton<IHttpMessageHandlerBuilderFilter, EveryWayOut>();
        services.AddHttpClient("outside").ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
        return services.BuildServiceProvider();
    }

    private static async Task<(string Key, string Cookie)> AskAsync(ServiceProvider clients, Uri at, string key, Action<HttpRequestMessage>? with = null)
    {
        using var http = clients.GetRequiredService<IHttpClientFactory>().CreateClient("outside");
        using var request = new HttpRequestMessage(HttpMethod.Get, at);
        request.Headers.Add("X-Key", key);
        with?.Invoke(request);
        using var answer = await http.SendAsync(request, TestContext.Current.CancellationToken);
        return (await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split('|') is [var said, var cookie] ? (said, cookie) : ("", "");
    }

    private sealed record Asked(string Method, string Path, string Cookie, string Body, string All);

    /// <summary>A made-up company that knows who asks by a key, and remembers them by a cookie.</summary>
    private sealed class Server(WebApplication app) : IAsyncDisposable
    {
        public ConcurrentQueue<Asked> Heard { get; } = [];
        public Uri At { get; private set; } = null!;

        public static async Task<Server> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var server = new Server(app);
            app.Run(async http =>
            {
                var (ask, cookie) = (http.Request, http.Request.Headers.Cookie.ToString());
                var body = await new StreamReader(ask.Body).ReadToEndAsync(http.RequestAborted);
                server.Heard.Enqueue(new(ask.Method, ask.Path, cookie, body, $"{ask.Path}{ask.QueryString} {string.Join('\n', ask.Headers.Select(h => $"{h.Key}: {h.Value}"))} {body}"));
                var key = ask.Headers["X-Key"].ToString();
                if (ask.Path == "/round" || ask.Path == "/see-other" || ask.Path == "/sends-on")
                {
                    if (key.Length > 0) http.Response.Headers.SetCookie = $"who={key}; Path=/";
                    http.Response.StatusCode = ask.Path == "/see-other" ? 303 : 302;
                    http.Response.Headers.Location = ask.Path == "/round" ? "/round" : "/";
                    return;
                }

                await http.Response.WriteAsync($"{key}|{cookie.Replace("who=", "", StringComparison.Ordinal)}", http.RequestAborted);
            });
            await app.StartAsync(TestContext.Current.CancellationToken);
            server.At = new(app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            return server;
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        private string scope = "";
        public List<(string, string)> All { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Add((formatter(state, exception), scope));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            scope = state.ToString()!;
            return new End(this);
        }

        private sealed class End(Lines of) : IDisposable
        {
            public void Dispose() => of.scope = "";
        }
    }

    [GeneratedRegex(@"\bnew [\w.]*(HttpClient|HttpMessageInvoker|Socket|SmtpClient|TcpClient|UdpClient|WebSocket|QuicConnection|(Amazon|Blob|Email|ServiceBus|Queue|Secret|Table|Graph)\w*Client(Options)?)\b\s*\(|\bHttpClient \w+ = new\(|\bAmazon\w+Client \w+;|ClientOptions \w+ \{ get; \} = new\(|WebRequest\.Create|GrpcChannel\.|ClientWebSocket\b|QuicConnection\.")]
    private static partial Regex Making();
}
