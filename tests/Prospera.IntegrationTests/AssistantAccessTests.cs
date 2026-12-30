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

/// <summary>How little an assistant's token opens in Prospera's API (ADR-0004), and what its tools may not do. Signing one in is Foyer's.</summary>
public class AssistantAccessTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>Everything an assistant's tools may call. Adding one is a decision about what leaves the house: see ADR-0004.</summary>
    private static readonly string[] Marked =
    [
        "AccountService/ListAccounts", "BudgetService/GetBudgetPeriod", "BudgetService/ListBudgets", "CategoryService/CountRuleMatches", "CategoryService/ListCategories", "GoalService/ListGoalProgress", "NetWorthService/GetMoneyInOut",
        "NetWorthService/GetNetWorth", "NetWorthService/GetNetWorthHistory", "PeopleService/ListPeople", "RecurringService/ListOccurrences", "ScenarioService/CompareScenarios",
        "ScenarioService/ListScenarios", "ScenarioService/TryChanges",
    ];

    /// <summary>Everything by which an assistant may change something. Adding one is a decision for the household: see Prospera's ADR-0006.</summary>
    private static readonly string[] Changing = ["CategoryService/CreateCategory", "CategoryService/CreateRule", "CategoryService/UpdateCategory"];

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
        return new(verb, "/prospera" + address) { Content = http.Body.Length == 0 ? null : new StringContent("{}", Encoding.UTF8, "application/json") };
    }

    /// <summary>An empty message by native gRPC.</summary>
    private static HttpRequestMessage Grpc(MethodDescriptor method)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/prospera/{method.Service.FullName}/{method.Name}")
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(new byte[5]),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        request.Headers.TE.Add(new("trailers"));
        return request;
    }

    private static HttpRequestMessage ListTools() => new(HttpMethod.Post, "/prospera/mcp")
    {
        Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        Headers = { Accept = { new("application/json"), new("text/event-stream") } },
    };

    [Fact]
    public async Task An_assistants_token_opens_nothing_in_the_api_by_itself()
    {
        using var client = fixture.WithAssistants.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.AssistantTokenAsync(ProsperaFixture.NewSubject()));

        Assert.True(Methods.Count > 80, $"{Methods.Count} methods");
        foreach (var make in new Func<MethodDescriptor, HttpRequestMessage>[] { Rest, Grpc })
        {
            Assert.Empty(await AnswersAsync(client, make, HttpStatusCode.Unauthorized));
        }
    }

    /// <summary>What Foyer lets a tool call is what the tool names. Prospera's own rule stands behind that, for every method there is.</summary>
    [Fact]
    public async Task Whatever_its_tool_was_allowed_only_marked_methods_answer_an_assistant_and_only_while_everyone_agrees()
    {
        await using var scene = await AssistantScene.EmptyAsync(fixture);
        using var client = await scene.AssistantAsync(fixture);
        foreach (var make in new Func<MethodDescriptor, HttpRequestMessage>[] { Rest, Grpc })
        {
            Assert.Empty(await AnswersAsync(client, make, HttpStatusCode.Forbidden));
            await scene.BothAllowAsync();
            Assert.Equal(Marked.Concat(Changing).Order(StringComparer.Ordinal), await AnswersAsync(client, make, HttpStatusCode.Forbidden));
            await scene.Sam.CallAsync<AssistantAccess>(HttpMethod.Post, "/prospera/v1/assistant:stop", new StopAssistantRequest());
            Assert.Empty(await AnswersAsync(client, make, HttpStatusCode.Forbidden));
        }
    }

    /// <summary>The methods answered with anything but this refusal.</summary>
    private static async Task<IReadOnlyList<string>> AnswersAsync(HttpClient client, Func<MethodDescriptor, HttpRequestMessage> make, HttpStatusCode refusal)
    {
        var opened = new List<string>();
        foreach (var method in Methods)
        {
            using var request = make(method);
            using var answer = await client.SendAsync(request, Ct);
            if (answer.StatusCode != refusal) opened.Add(NameOf(method));
        }

        return [.. opened.Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void The_marked_methods_are_these_and_no_others()
    {
        Assert.Equal(Marked, With<AssistantMayReadAttribute>());
        Assert.Equal(Changing, With<AssistantMayChangeAttribute>());

        static IEnumerable<string> With<T>() where T : Attribute => typeof(Server.ProsperaModule).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<T>() is not null)
            .Select(m => $"{m.DeclaringType!.BaseType!.DeclaringType!.Name}/{m.Name}").Order(StringComparer.Ordinal);
    }

    /// <summary>What an assistant changes by them is a category or a rule, with its line in the change record, and nothing else in the whole database.</summary>
    [Fact]
    public async Task The_changing_methods_change_categories_rules_and_the_record_and_nothing_else()
    {
        await using var scene = await AssistantScene.CreateAsync(fixture);
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);
        // The version is what tells remembered answers that something changed.
        string[] theirs = ["categories", "category_rules", "changes", "changed_fields", "household_version"];
        var before = await RowsAsync(scene, theirs);

        var pets = await assistant.CallAsync<Category>(HttpMethod.Post, "/prospera/v1/categories", new CreateCategoryRequest { Name = "Pets", Group = "Animals", Kind = CategoryKind.Spending });
        await assistant.CallAsync<Category>(HttpMethod.Put, $"/prospera/v1/categories/{pets.Id}", new UpdateCategoryRequest { Id = pets.Id, Version = pets.Version, Name = "Dog", Group = "Animals", Kind = CategoryKind.Spending });
        // All three purchases have this in their description.
        await assistant.CallAsync<CategoryRule>(HttpMethod.Post, "/prospera/v1/rules", new CreateRuleRequest { Text = "zqdescription", CategoryId = pets.Id });

        Assert.Equal(before, await RowsAsync(scene, theirs));
    }

    [Fact]
    public async Task No_marked_method_changes_a_row()
    {
        await using var scene = await AssistantScene.CreateAsync(fixture);
        // One whose budget would once have been made by reading it.
        using var kim = await fixture.ApiClientAsync(scene.Host, ProsperaRoles.Member, ProsperaFixture.NewSubject("kim"));
        await kim.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        await scene.BothAllowAsync();
        await scene.AllowAsync(kim);
        using var assistant = await scene.AssistantAsync(fixture);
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
        await Ask("CategoryService/CountRuleMatches", HttpMethod.Post, "/prospera/v1/rules:count", new CountRuleMatchesRequest { Text = "shop" });
        await Ask("CategoryService/ListCategories", HttpMethod.Get, "/prospera/v1/categories?include_archived=true");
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
    public async Task An_assistant_is_told_the_names_and_kinds_of_what_ifs_and_none_of_their_figures()
    {
        await using var scene = await AssistantScene.CreateAsync(fixture);
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);
        foreach (var change in new ScenarioChange[]
        {
            new() { ChangePay = new() { PayId = scene.Pay.Id, From = Household.Day(2027, 3, 1), GrossYearlyCents = 14_000_000 } },
            new() { AddPay = new() { Name = "Weekend job", PersonId = scene.Home.Alex.Id, AccountId = scene.Everyday.Id, GrossYearlyCents = 1_000_000, NetPerPayCents = 30_000, Frequency = Frequency.Fortnightly, First = Household.Day(2027, 3, 5) } },
        })
        {
            await scene.Home.PostAsync<Scenario>($"/prospera/v1/scenarios/{scene.Raise.Id}/changes", new AddChangeRequest { Change = change });
        }

        var whole = (await scene.Home.GetAsync<ListScenariosResponse>("/prospera/v1/scenarios")).Scenarios;

        var told = (await assistant.CallAsync<ListScenariosResponse>(HttpMethod.Get, "/prospera/v1/scenarios")).Scenarios;

        Assert.Equal([14_000_000, 1_000_000], whole.Single(s => s.Id == scene.Raise.Id).Changes.Skip(1).Select(c => c.ChangePay?.GrossYearlyCents ?? c.AddPay.GrossYearlyCents));
        Assert.Equal(whole.Select(s => (s.Id, s.Name)), told.Select(s => (s.Id, s.Name)));
        Assert.Equal(whole.SelectMany(s => s.Changes).Select(c => (c.Id, c.ChangeCase)), told.SelectMany(s => s.Changes).Select(c => (c.Id, c.ChangeCase)));
        Assert.All(told, s => Assert.Equal(("", "", 0u), (s.Note, s.CreatedByPersonId, s.Version)));
        foreach (var change in told.SelectMany(s => s.Changes))
        {
            Assert.Equal(("", 0u), (change.Summary, change.Version));
            var kind = (Google.Protobuf.IMessage)ScenarioChange.Descriptor.Oneofs[0].Accessor.GetCaseFieldDescriptor(change).Accessor.GetValue(change);
            Assert.All(kind.Descriptor.Fields.InDeclarationOrder().Where(f => f.Name != "name"), f => Assert.True(
                f.HasPresence ? !f.Accessor.HasValue(kind) : f.IsRepeated ? ((System.Collections.IList)f.Accessor.GetValue(kind)).Count == 0 : Equals(f.Accessor.GetValue(kind), f.FieldType == Google.Protobuf.Reflection.FieldType.String ? "" : Activator.CreateInstance(f.Accessor.GetValue(kind).GetType())),
                $"{change.ChangeCase}.{f.Name}"));
        }
    }

    [Fact]
    public async Task It_answers_so_many_requests_a_minute_and_strangers_use_none_of_them()
    {
        await using var factory = fixture.WithAssistants.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(new AssistantLimit(2))));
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
        var tables = await db.Database.SqlQueryRaw<string>("SELECT tablename::text AS \"Value\" FROM pg_tables WHERE schemaname = 'prospera' ORDER BY 1").ToListAsync(Ct);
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
