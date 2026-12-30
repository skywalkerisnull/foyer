using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Prospera.Server;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Mcp;

namespace Prospera.UnitTests;

/// <summary>
/// Prospera's tools run as Foyer's own server runs them (its ADR-0006): made from <see cref="IModule.Tools"/> with the server's usual way of reading and writing, and with only the services
/// that <see cref="ProsperaModule.AddClient"/> adds, as in a front whose Prospera is in another container. The API is a stand-in.
/// </summary>
public sealed class AssistantToolsTests : IDisposable
{
    private const string Category = "0b9a1f6e-2f0f-4a52-9c39-6f3c1d1b7a01", Token = "the-assistants-token";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly IModule Module = new ProsperaModule();
    private static readonly IReadOnlyList<MethodInfo> Methods = [.. Module.Tools.SelectMany(t => t.GetMethods()).Where(m => m.IsDefined(typeof(McpServerToolAttribute)))];

    private readonly Api api = new();
    private readonly ServiceProvider services;

    public AssistantToolsTests()
    {
        var all = new ServiceCollection();
        all.AddLogging().AddSingleton(TimeProvider.System).AddHttpContextAccessor().AddTransient<AccessTokenHandler>();
        // Foyer's own, which every front has.
        all.AddSingleton<ISettings, Usual>().AddSingleton<IZones, Usual>();
        all.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        Module.AddClient(all, new ConfigurationBuilder().Build());
        all.ConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = api));
        services = all.BuildServiceProvider();
        Asks(new Claim(Roles.AssistantClaim, "helper"));
    }

    public void Dispose() => services.Dispose();

    private HttpContext Asks(params Claim[] more)
    {
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity([new("iss", "https://sign.in"), new("sub", "alex"), new(Roles.ClaimType, Roles.Adult), .. more], "test")) };
        http.Request.Headers.Authorization = "Bearer " + Token;
        return services.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
    }

    private async Task<string> CallAsync(string name, object? arguments = null)
    {
        await using var scope = services.CreateAsyncScope();
        var method = Methods.Single(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name == name);
        var tool = McpServerTool.Create(method, r => ActivatorUtilities.CreateInstance(r.Services!, method.DeclaringType!), new() { Services = scope.ServiceProvider });
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), new McpServerOptions(), null, scope.ServiceProvider);
        var call = new CallToolRequestParams { Name = name, Arguments = JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => p.Value) };
        var result = await tool.InvokeAsync(new RequestContext<CallToolRequestParams>(server, new JsonRpcRequest { Method = RequestMethods.ToolsCall }, call) { Services = scope.ServiceProvider }, Ct);
        Assert.NotEqual(true, result.IsError);
        return string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
    }

    /// <summary>Foyer's server passes on what an <see cref="McpException"/> says and nothing of any other failure.</summary>
    private async Task<string> RefusedAsync(string name, object? arguments = null) => (await Assert.ThrowsAsync<McpException>(() => CallAsync(name, arguments))).Message;

    private async Task<string?> SaysAsync(string text, string category)
    {
        await using var scope = services.CreateAsyncScope();
        return await ActivatorUtilities.CreateInstance<CategoryTools>(scope.ServiceProvider)
            .SaysAddRuleAsync(new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement(text), ["category"] = JsonSerializer.SerializeToElement(category) }, Ct);
    }

    /// <summary>A front lets a tool call the methods it names and no others, so between them they name every marked one, and each has its call written down.</summary>
    [Fact]
    public void Every_tool_names_what_it_calls_and_nothing_that_isnt_marked()
    {
        var marked = typeof(ProsperaModule).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.IsDefined(typeof(AssistantMayReadAttribute)) || m.IsDefined(typeof(AssistantMayChangeAttribute)) || m.IsDefined(typeof(AssistantRecordsAttribute))).Select(m => m.Name).Order();
        var named = Methods.Select(m => m.GetCustomAttribute<RpcAttribute>()!.Names).ToList();

        Assert.Equal(15, Methods.Count);
        Assert.All(named, n => Assert.Contains("RecordAssistantCall", n));
        Assert.Equal(marked, named.SelectMany(n => n).Distinct().Order());
        // Only what the person is asked may count.
        var says = typeof(CategoryTools).GetMethod(nameof(CategoryTools.SaysAddRuleAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(["ListCategories", "CountRuleMatches", "RecordAssistantCall"], says.GetCustomAttribute<RpcAttribute>()!.Names);
        Assert.Equal(["add_rule"], Methods.Where(m => m.IsDefined(typeof(AsksFirstAttribute))).Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name));
        Assert.All(Methods, m => Assert.StartsWith("Answer`1", m.ReturnType.GetGenericArguments()[0].Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_answer_is_written_as_Prospera_writes_it_and_only_after_its_call_is_written_down()
    {
        Assert.Equal($$"""{"categories":[{"id":"{{Category}}","name":"Kids' food","group":"Food","kind":"spending"}]}""", await CallAsync("list_categories"));

        Assert.Equal(["GET categories", "POST assistant/calls"], api.Asked);
        Assert.Equal("""{"tool":"list_categories","rows":1,"seen":["alex"]}""", Assert.Single(api.Recorded));
    }

    [Theory]
    [InlineData("ASSISTANT_VERDICT_NOT_AGREED", "You haven't let AI assistants in")]
    [InlineData("ASSISTANT_VERDICT_CHANGED", "Ask again")]
    [InlineData("ASSISTANT_VERDICT_NOT_LINKED", "isn't linked to a person")]
    [InlineData("", "there is no answer")]
    public async Task Nothing_is_answered_that_Prospera_refuses_or_cannot_write_down(string verdict, string expected)
    {
        api.Verdict = verdict;
        foreach (var tool in (string[])["list_categories", "get_overview"])
        {
            var said = await RefusedAsync(tool);
            Assert.Contains(expected, said, StringComparison.Ordinal);
            Assert.DoesNotContain("Kids", said, StringComparison.Ordinal);
        }
    }

    /// <summary>What is said goes by who hasn't agreed, never by what they have.</summary>
    [Fact]
    public async Task Each_answer_that_isnt_of_the_whole_household_says_so_first()
    {
        Assert.StartsWith("""{"accounts":""", await CallAsync("list_accounts"), StringComparison.Ordinal);

        api.LeftOut = """["Sam\u202e"]""";
        var said = JsonNode.Parse(await CallAsync("list_accounts"))!.AsObject();
        Assert.Equal(["covers", "accounts"], said.Select(p => p.Key));
        Assert.Equal(AssistantGate.Covers(["Sam"]), (string?)said["covers"]);
        Assert.StartsWith("Not the whole household: Sam hasn't let AI assistants in.", AssistantGate.Covers(["Sam"]), StringComparison.Ordinal);
        Assert.StartsWith("Not the whole household: Sam and Kim haven't let AI assistants in.", AssistantGate.Covers(["Sam", "Kim"]), StringComparison.Ordinal);
        // The categories are everyone's.
        Assert.DoesNotContain("covers", await CallAsync("list_categories"), StringComparison.Ordinal);
        Assert.Contains("\"covers\"", McpSetup.Guide, StringComparison.Ordinal);
    }

    /// <summary>The API says with each answer whose records it is from, and is told when the call is written down. One call's answers can be from before and after somebody's yes.</summary>
    [Fact]
    public async Task Whose_records_an_answer_is_from_is_handed_back()
    {
        api.Seen.Enqueue("alex,sam");
        await CallAsync("get_net_worth");
        Assert.Equal(["alex", "alex,sam"], JsonNode.Parse(api.Recorded[^1])!["seen"]!.AsArray().Select(s => (string)s!).Order(StringComparer.Ordinal));
        await CallAsync("get_net_worth");
        Assert.Equal(["alex"], JsonNode.Parse(api.Recorded[^1])!["seen"]!.AsArray().Select(s => (string)s!));
    }

    [Fact]
    public async Task The_api_refusing_is_said_as_the_agreement_that_is_missing()
    {
        (api.Forbids, api.Verdict) = (true, "ASSISTANT_VERDICT_NOT_AGREED");
        Assert.StartsWith("You haven't let AI assistants in", await RefusedAsync("list_categories"), StringComparison.Ordinal);
        Assert.StartsWith("You haven't let AI assistants in", (await Assert.ThrowsAsync<McpException>(() => SaysAsync("shop", Category))).Message, StringComparison.Ordinal);
        Assert.All(api.Recorded, r => Assert.Contains("\"refused\":true", r, StringComparison.Ordinal));

        // They agree, but change records themselves.
        api.Verdict = "ASSISTANT_VERDICT_GIVE";
        Assert.Contains("may not change records", await RefusedAsync("add_category", new { name = "Pets", group = "Animals", kind = "spending" }), StringComparison.Ordinal);
    }

    /// <summary>Foyer's own Lumen runs tools with the person's token. The API would then leave nothing out.</summary>
    [Fact]
    public async Task Whoever_isnt_an_assistant_is_told_nothing()
    {
        Asks();
        foreach (var method in Methods.Where(m => m.GetParameters().All(p => p.HasDefaultValue || p.Name is "call" or "ct")))
        {
            Assert.Contains("only an AI assistant", await RefusedAsync(method.GetCustomAttribute<McpServerToolAttribute>()!.Name!), StringComparison.Ordinal);
        }

        await Assert.ThrowsAsync<McpException>(() => SaysAsync("shop", Category));
        Assert.Empty(api.Asked);
    }

    [Fact]
    public async Task Arguments_are_read_by_their_own_names_and_one_no_tool_has_is_refused()
    {
        await CallAsync("add_category", new { name = "Pets", group = "Animals", kind = "income" });
        Assert.Contains("CATEGORY_KIND_INCOME", api.Sent[^2], StringComparison.Ordinal);
        Assert.Contains("\"changed\":true", api.Recorded[^1], StringComparison.Ordinal);
        Assert.Contains("Check them against", await RefusedAsync("change_category", new { category = Category, name = "x", kind = "income" }), StringComparison.Ordinal);
        Assert.Contains("a new name, a group", await RefusedAsync("change_category", new { category = Category }), StringComparison.Ordinal);
        Assert.Contains("not an id", await RefusedAsync("change_category", new { category = "../rules", name = "x" }), StringComparison.Ordinal);
        // Before the tool is reached, so not in Prospera's words: but there is no answer either.
        foreach (var wrong in new object[] { new { name = "x", group = "y", kind = "transfer" }, new { name = "x", group = "y", kind = 7 }, new { name = "x" } })
            await Assert.ThrowsAnyAsync<Exception>(() => CallAsync("add_category", wrong));
    }

    [Fact]
    public void A_what_if_is_read_by_the_names_it_is_described_with()
    {
        var method = Methods.Single(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name == "try_what_if");
        var schema = McpServerTool.Create(method, _ => null!, new() { Services = services }).ProtocolTool.InputSchema;
        Assert.Equal(["changes", "years"], schema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        var fields = schema.GetProperty("properties").GetProperty("changes").GetProperty("items").GetProperty("properties");
        Assert.Contains("buy_investment_property", fields.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.All((string[])["amount_cents", "from_account_id", "how_often", "whose_rates", "owners"], f => Assert.True(fields.TryGetProperty(f, out _), f));

        var change = JsonSerializer.Deserialize<WhatIfChange>("""{"kind":"set_rate","rate_bp":500,"account_id":"a","how_often":"four_weekly","owners":[{"person_id":"p","share_bp":10000}]}""", McpJsonUtilities.DefaultOptions)!;
        Assert.Equal((WhatIfKind.SetRate, 500, "a", HowOften.FourWeekly, 10000), (change.Kind, change.RateBp, change.AccountId, change.HowOften, change.Owners![0].ShareBp));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WhatIfChange>("""{"kind":"set_inflation","rate_bp":500,"gross_pay":1}""", McpJsonUtilities.DefaultOptions));
    }

    /// <summary>Foyer asks before it runs the tool, in these words.</summary>
    [Theory]
    [InlineData(0, "No payment already here matches.")]
    [InlineData(1, "1 payment already here matches. Adding the rule changes none.")]
    [InlineData(12, "12 payments already here match. Adding the rule changes none.")]
    public async Task Before_a_rule_is_added_its_person_is_told_how_many_payments_it_matches_and_the_assistant_isnt(int matches, string expected)
    {
        api.Matches = matches;

        var says = await SaysAsync("corner \u201cshop\u201d\n", Category);

        Assert.StartsWith($"Add a rule: new payments with \u201ccorner 'shop'\u201d in their description go to \u201cKids' food\u201d in \u201cFood\u201d. {expected}", says, StringComparison.Ordinal);
        Assert.Equal(["GET categories", "POST rules:count"], api.Asked);
        Assert.Equal("""{"category":"Kids' food","group":"Food","works_on":"new payments only"}""", await CallAsync("add_rule", new { text = "shop", category = Category }));
        Assert.DoesNotContain("POST rules:count", api.Asked.Skip(2));
        Assert.Equal("""{"tool":"add_rule","rows":1,"changed":true,"seen":["alex"]}""", Assert.Single(api.Recorded));
        await Assert.ThrowsAnyAsync<Exception>(() => SaysAsync("shop", "../rules"));
    }

    /// <summary>The word that lets the question count is for one text, one token and half a minute.</summary>
    [Fact]
    public async Task The_word_for_counting_is_good_for_its_own_question_only()
    {
        await SaysAsync("shop", Category);
        var question = services.GetRequiredService<RuleQuestion>();
        var http = Asks(new Claim(Roles.AssistantClaim, "helper"));
        Assert.False(question.IsAsked(http));

        http.Request.Headers[RuleQuestion.Header] = api.Word;
        Assert.True(question.IsAsked(http) && question.IsAbout(http, "shop"));
        Assert.False(question.IsAbout(http, "sho"));
        http.Request.Headers.Authorization = "Bearer another";
        Assert.False(question.IsAsked(http));
        http.Request.Headers.Authorization = "Bearer " + Token;
        foreach (var forged in new[] { "", "yes", new('x', 5000), new RuleQuestion(new EphemeralDataProtectionProvider(), TimeProvider.System).Word("shop", Token) })
        {
            http.Request.Headers[RuleQuestion.Header] = forged;
            Assert.False(question.IsAsked(http));
        }

        var keys = new EphemeralDataProtectionProvider();
        http.Request.Headers[RuleQuestion.Header] = new RuleQuestion(keys, new Then(-31)).Word("shop", Token);
        Assert.False(new RuleQuestion(keys, TimeProvider.System).IsAsked(http));
    }

    /// <summary>Foyer tells an assistant when what it would do has changed since the yes. A payment that has come in must not be that.</summary>
    [Fact]
    public async Task A_count_stays_for_as_long_as_its_question_can()
    {
        var asked = new Prospera.Server.Data.RuleCountEntity { Id = [1] };
        Assert.Equal(3, await AtAsync(0, 3));
        // Asked again near the end, and worked out again for its yes after the first would have run out.
        Assert.Equal(3, await AtAsync(170, 4));
        Assert.Equal(3, await AtAsync(170 + 149, 5));
        // Every question lasts as long: this one is from when the last was worked out.
        Assert.Equal(3, await AtAsync(170 + 149 + 179, 6));
        Assert.Equal(7, await AtAsync(170 + 149 + 179 + 180, 7));

        // Another reader each time, as after a restart: only the row is kept.
        Task<int> AtAsync(int minutes, int there) => new AskedCounts(new At(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero).AddMinutes(minutes))).AskAsync(asked, () => Task.FromResult(there));
    }

    /// <summary>The longest that Foyer can be told to keep a question and a yes, which it holds whatever this says.</summary>
    [Fact]
    public void A_count_outlasts_the_longest_question_and_its_yes() => Assert.True(AskedCounts.Kept >= TimeSpan.FromHours(2) + TimeSpan.FromMinutes(30));

    [Fact]
    public void They_answer_so_many_calls_a_minute()
    {
        Assert.Equal(60, services.GetRequiredService<AssistantLimit>().PerMinute);
        using var pace = new AssistantPace(new(2));
        Assert.Equal([true, true, false], new[] { pace.Take(), pace.Take(), pace.Take() });
    }

    internal sealed class Usual : ISettings, IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.Utc;
        public T Get<T>(Setting<T> setting, Whom whom = default) => setting.Of(setting.Usual);
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Then(int seconds) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddSeconds(seconds);
    }

    /// <summary>The API as far as these tools need it.</summary>
    private sealed class Api : HttpMessageHandler
    {
        public int Matches { get; set; }
        public bool Forbids { get; set; }
        /// <summary>What becomes of an answer; empty when it can't be written down.</summary>
        public string Verdict { get; set; } = "ASSISTANT_VERDICT_GIVE";
        /// <summary>The names of whoever hasn't agreed, as JSON.</summary>
        public string LeftOut { get; set; } = "[]";
        /// <summary>Whose records the next answers are from; alex's when there is none.</summary>
        public Queue<string> Seen { get; } = [];
        public string? Word { get; private set; }
        public List<string> Asked { get; } = [];
        public List<string> Sent { get; } = [];
        public List<string> Recorded { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath["/prospera/v1/".Length..];
            var sent = request.Content is null ? "" : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.ToJsonString();
            Asked.Add($"{request.Method} {path}");
            Sent.Add(sent);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            if (request.Headers.TryGetValues(RuleQuestion.Header, out var words)) Word = words.Single();
            if (path == "assistant/calls")
            {
                Recorded.Add(sent);
                return Verdict.Length == 0 ? new(HttpStatusCode.InternalServerError) : Json($$"""{"verdict":"{{Verdict}}","leftOut":{{LeftOut}}}""");
            }

            const string One = $$"""{"id":"{{Category}}","name":"Kids' food","group":"Food","kind":"CATEGORY_KIND_SPENDING"}""";
            if (Forbids) return new(HttpStatusCode.Forbidden);
            var answer = Json((request.Method.Method, path) switch
            {
                ("GET", "categories") => $$"""{"categories":[{{One}}]}""",
                ("POST", "categories") => One,
                ("POST", "rules:count") => $$"""{"count":{{Matches}}}""",
                ("GET", "net-worth" or "net-worth/history") => """{"date":{"year":2026,"month":12,"day":30},"household":{}}""",
                _ => "{}",
            });
            answer.Headers.Add(AssistantAgreements.SeenHeader, Seen.TryDequeue(out var seen) ? seen : "alex");
            return answer;

            static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }
}
