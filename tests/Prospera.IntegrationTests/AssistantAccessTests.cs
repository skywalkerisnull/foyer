using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Google.Api;
using Google.Protobuf.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Mcp;

namespace Prospera.IntegrationTests;

/// <summary>Who gets into <c>/mcp</c>, and how little an assistant's token opens anywhere else (ADR-0004).</summary>
[Collection(ProsperaCollection.Name)]
public class AssistantAccessTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>Everything an assistant's tools may call. Adding one is a decision about what leaves the house: see ADR-0004.</summary>
    private static readonly string[] Marked =
    [
        "AccountService/ListAccounts", "BudgetService/GetBudgetPeriod", "BudgetService/ListBudgets", "GoalService/ListGoalProgress", "NetWorthService/GetMoneyInOut",
        "NetWorthService/GetNetWorth", "NetWorthService/GetNetWorthHistory", "PeopleService/ListPeople", "RecurringService/ListOccurrences", "ScenarioService/CompareScenarios",
        "ScenarioService/ListScenarios", "ScenarioService/TryChanges",
    ];

    private static readonly IReadOnlyList<MethodDescriptor> Methods =
    [
        .. typeof(PeopleReflection).Assembly.GetTypes().Where(t => t.Namespace == "Prospera.Contracts.V1" && t.Name.EndsWith("Reflection", StringComparison.Ordinal))
            .Select(t => (FileDescriptor)t.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!).SelectMany(f => f.Services).SelectMany(s => s.Methods),
    ];

    private static string NameOf(MethodDescriptor method) => $"{method.Service.Name}/{method.Name}";

    private static HttpRequestMessage Rest(MethodDescriptor method)
    {
        var http = method.GetOptions().GetExtension(AnnotationsExtensions.Http);
        var (verb, pattern) = http.PatternCase switch
        {
            HttpRule.PatternOneofCase.Get => (HttpMethod.Get, http.Get),
            HttpRule.PatternOneofCase.Post => (HttpMethod.Post, http.Post),
            HttpRule.PatternOneofCase.Put => (HttpMethod.Put, http.Put),
            HttpRule.PatternOneofCase.Patch => (HttpMethod.Patch, http.Patch),
            HttpRule.PatternOneofCase.Delete => (HttpMethod.Delete, http.Delete),
            _ => throw new InvalidOperationException($"{method.FullName} has no address this test knows."),
        };
        var address = System.Text.RegularExpressions.Regex.Replace(pattern, @"\{[^}]+\}", Guid.NewGuid().ToString());
        return new(verb, address) { Content = http.Body.Length == 0 ? null : new StringContent("{}", Encoding.UTF8, "application/json") };
    }

    /// <summary>An empty message by native gRPC.</summary>
    private static HttpRequestMessage Grpc(MethodDescriptor method)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/{method.Service.FullName}/{method.Name}")
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(new byte[5]),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        request.Headers.TE.Add(new("trailers"));
        return request;
    }

    private static HttpRequestMessage ListTools() => new(HttpMethod.Post, "/mcp")
    {
        Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        Headers = { Accept = { new("application/json"), new("text/event-stream") } },
    };

    private async Task<HttpStatusCode> ToolsAsync(string? scope)
    {
        using var client = fixture.Factory.CreateClient();
        if (scope is not null) client.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.AccessTokenAsync(scope, ProsperaFixture.NewSubject()));
        using var answer = await client.SendAsync(ListTools(), Ct);
        return answer.StatusCode;
    }

    [Fact]
    public async Task A_cookie_never_opens_it()
    {
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var post = await browser.SendAsync(ListTools(), Ct);
        using var get = await browser.GetAsync("/mcp", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        Assert.False(get.IsSuccessStatusCode);
        Assert.Null(get.Headers.Location);
    }

    [Theory]
    [InlineData("assistant_read", HttpStatusCode.OK)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("member", HttpStatusCode.Unauthorized)] // the pages' own
    [InlineData("access_as_user", HttpStatusCode.Unauthorized)]
    [InlineData("assistant_no_scope", HttpStatusCode.Unauthorized)]
    [InlineData("assistant_other_client", HttpStatusCode.Unauthorized)]
    [InlineData("assistant_no_role", HttpStatusCode.Unauthorized)]
    public async Task Only_an_assistants_own_token_opens_it(string? scope, HttpStatusCode expected) => Assert.Equal(expected, await ToolsAsync(scope));

    [Fact]
    public async Task Without_a_token_it_says_where_to_sign_in()
    {
        using var client = fixture.Factory.CreateClient();

        using var refused = await client.SendAsync(ListTools(), Ct);
        using var metadata = JsonDocument.Parse(await client.GetStringAsync("/.well-known/oauth-protected-resource/mcp", Ct));

        Assert.Contains("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"", refused.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal(fixture.Issuer, metadata.RootElement.GetProperty("authorization_servers")[0].GetString());
        Assert.Equal(["assistant_read"], metadata.RootElement.GetProperty("scopes_supported").EnumerateArray().Select(s => s.GetString()!));
    }

    [Fact]
    public async Task Without_the_setting_there_is_no_such_address()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Auth:AssistantAudience", ""));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.AccessTokenAsync(ProsperaRoles.Member, ProsperaFixture.NewSubject()));
        using var assistant = factory.CreateClient();
        assistant.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.AssistantTokenAsync(ProsperaFixture.NewSubject()));

        using var member = await client.SendAsync(ListTools(), Ct);
        using var refused = await assistant.SendAsync(ListTools(), Ct);
        var access = await client.CallAsync<AssistantAccess>(HttpMethod.Get, "/prospera/v1/assistant");

        Assert.Equal(HttpStatusCode.NotFound, member.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.False(access.Available);
    }

    [Fact]
    public async Task An_assistants_token_opens_nothing_in_the_api_with_or_without_a_guessed_secret()
    {
        var token = new AuthenticationHeaderValue("Bearer", await fixture.AssistantTokenAsync(ProsperaFixture.NewSubject()));
        using var client = fixture.Factory.CreateClient();
        var opened = new List<string>();
        foreach (var method in Methods)
        {
            foreach (var secret in new[] { null, "", new string('0', 64), "true" })
            {
                foreach (var request in new[] { Rest(method), Grpc(method) })
                {
                    request.Headers.Authorization = token;
                    if (secret is not null) request.Headers.TryAddWithoutValidation(AssistantLoopback.Header, secret);
                    using var answer = await client.SendAsync(request, Ct);
                    if (answer.StatusCode != HttpStatusCode.Unauthorized) opened.Add($"{request.RequestUri} {(int)answer.StatusCode}");
                }
            }
        }

        Assert.True(Methods.Count > 80, $"{Methods.Count} methods");
        Assert.Empty(opened);
    }

    [Fact]
    public async Task Even_with_the_real_secret_only_marked_methods_answer_an_assistant()
    {
        var token = new AuthenticationHeaderValue("Bearer", await fixture.AssistantTokenAsync(ProsperaFixture.NewSubject()));
        using var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(AssistantLoopback.Header, AssistantScene.SecretOf(fixture.Factory.Services));
        foreach (var make in new Func<MethodDescriptor, HttpRequestMessage>[] { Rest, Grpc })
        {
            var opened = new List<string>();
            foreach (var method in Methods)
            {
                using var request = make(method);
                request.Headers.Authorization = token;
                using var answer = await client.SendAsync(request, Ct);
                if (answer.StatusCode != HttpStatusCode.Forbidden) opened.Add(NameOf(method));
                Assert.NotEqual(HttpStatusCode.Unauthorized, answer.StatusCode);
            }

            Assert.Equal(Marked, opened.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void The_marked_methods_are_these_and_no_others()
    {
        var marked = typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<AssistantMayReadAttribute>() is not null)
            .Select(m => $"{m.DeclaringType!.BaseType!.DeclaringType!.Name}/{m.Name}").Order(StringComparer.Ordinal);

        Assert.Equal(Marked, marked);
    }

    [Fact]
    public async Task The_secret_gives_a_persons_own_token_nothing_and_is_not_logged()
    {
        var secret = AssistantScene.SecretOf(fixture.Factory.Services);
        using var client = await fixture.ApiClientAsync(ProsperaRoles.Member, ProsperaFixture.NewSubject());
        client.DefaultRequestHeaders.Add(AssistantLoopback.Header, secret);

        using var answer = await client.GetAsync("/prospera/v1/people", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_marked_method_changes_a_row()
    {
        await using var scene = await AssistantScene.CreateAsync(fixture);
        // One whose budget would once have been made by reading it.
        await scene.Home.PostAsync<Person>("/prospera/v1/people", new CreatePersonRequest { DisplayName = "Kim" });
        using var assistant = await scene.AssistantAsync(fixture, scene.Secret);
        var budgets = (await assistant.CallAsync<ListBudgetsResponse>(HttpMethod.Get, "/prospera/v1/budgets")).Budgets;
        var before = await RowsAsync(scene);

        var called = new HashSet<string>();
        async Task Ask(string name, HttpMethod verb, string url, Google.Protobuf.IMessage? body = null)
        {
            using var answer = await assistant.CallRawAsync(verb, url, body);
            Assert.True(answer.IsSuccessStatusCode, $"{name}: {(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync(Ct)}");
            called.Add(name);
        }

        await Ask("AccountService/ListAccounts", HttpMethod.Get, "/prospera/v1/accounts?include_closed=true");
        await Ask("BudgetService/ListBudgets", HttpMethod.Get, "/prospera/v1/budgets");
        foreach (var budget in budgets) await Ask("BudgetService/GetBudgetPeriod", HttpMethod.Get, $"/prospera/v1/budgets/{budget.Id}/period?view=1");
        await Ask("GoalService/ListGoalProgress", HttpMethod.Get, "/prospera/v1/goals:progress");
        await Ask("NetWorthService/GetMoneyInOut", HttpMethod.Get, "/prospera/v1/money-in-out?year=2026&month=12");
        await Ask("NetWorthService/GetNetWorth", HttpMethod.Get, "/prospera/v1/net-worth");
        await Ask("NetWorthService/GetNetWorthHistory", HttpMethod.Get, "/prospera/v1/net-worth/history?range=3");
        await Ask("PeopleService/ListPeople", HttpMethod.Get, "/prospera/v1/people");
        await Ask("RecurringService/ListOccurrences", HttpMethod.Get, "/prospera/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=1&to.year=2027&to.month=3&to.day=1");
        await Ask("ScenarioService/ListScenarios", HttpMethod.Get, "/prospera/v1/scenarios");
        await Ask("ScenarioService/CompareScenarios", HttpMethod.Post, "/prospera/v1/scenarios:compare", new CompareScenariosRequest { Years = 5, Combinations = { new Combination { ScenarioIds = { scene.Rates.Id } } } });
        await Ask("ScenarioService/TryChanges", HttpMethod.Post, "/prospera/v1/scenarios:try",
            new TryChangesRequest { Years = 5, Changes = { new ScenarioChange { EndFlow = new() { FlowId = scene.Power.Id, On = Household.Day(2027, 3, 1) } } } });

        Assert.Equal(Marked, called.Order(StringComparer.Ordinal));
        Assert.Equal(4, budgets.Count);
        Assert.Equal(before, await RowsAsync(scene));
    }

    [Fact]
    public async Task It_answers_so_many_requests_a_minute_and_strangers_use_none_of_them()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(new AssistantLimit(2))));
        using var stranger = factory.CreateClient();
        using var assistant = factory.CreateClient();
        assistant.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.AssistantTokenAsync(ProsperaFixture.NewSubject()));

        for (var i = 0; i < 5; i++)
        {
            using var refused = await stranger.SendAsync(ListTools(), Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            using var answer = await assistant.SendAsync(ListTools(), Ct);
            answers.Add(answer.StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], answers);
        Assert.Equal(60, new AssistantLimit().PerMinute);
    }

    /// <summary>Every table's rows with the transaction that last wrote each, so that even writing the same again shows.</summary>
    internal static Task<string> RowsAsync(AssistantScene scene, params string[] except) => RowsAsync(scene.Host, except);

    private static async Task<string> RowsAsync(ProsperaFactory host, string[] except)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Server.Data.ProsperaDbContext>();
        var tables = await db.Database.SqlQueryRaw<string>("SELECT tablename::text AS \"Value\" FROM pg_tables WHERE schemaname = 'public' ORDER BY 1").ToListAsync(Ct);
        Assert.Contains("assistant_calls", tables);
        var rows = new StringBuilder();
        foreach (var table in tables.Except(except))
        {
#pragma warning disable EF1002 // the names come from the database itself
            rows.Append(table).Append(": ").AppendLine((await db.Database.SqlQueryRaw<string>(
                $"SELECT count(*) || ' ' || coalesce(md5(string_agg(t.xmin::text || t::text, '|' ORDER BY t.ctid)), '') AS \"Value\" FROM \"{table}\" t").ToListAsync(Ct))[0]);
#pragma warning restore EF1002
        }

        return rows.ToString();
    }
}
