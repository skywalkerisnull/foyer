using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Google.Api;
using Google.Protobuf.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>How little an assistant's token opens in Prospera's API (ADR-0004), and what its tools may not do. Signing one in is Foyer's.</summary>
public class AssistantAccessTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>Everything an assistant's tools may call. Adding one is a decision about what leaves the house: see ADR-0004.</summary>
    private static readonly string[] Marked =
    [
        "AccountService/ListAccounts", "BudgetService/GetBudgetPeriod", "BudgetService/ListBudgets", "CategoryService/ListCategories", "GoalService/ListGoalProgress", "NetWorthService/GetMoneyInOut",
        "NetWorthService/GetNetWorth", "NetWorthService/GetNetWorthHistory", "PeopleService/ListPeople", "RecurringService/ListOccurrences", "ScenarioService/CompareScenarios",
        "ScenarioService/ListScenarios", "ScenarioService/TryChanges",
    ];

    /// <summary>Everything by which an assistant may change something. Adding one is a decision for the household: see Prospera's ADR-0006.</summary>
    private static readonly string[] Changing = ["CategoryService/CreateCategory", "CategoryService/CreateRule", "CategoryService/UpdateCategory"];

    /// <summary>What writes a call down answers whether or not anyone agrees, and tells no more than that.</summary>
    private const string Records = "AssistantService/RecordAssistantCall";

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
    public async Task Whatever_its_tool_was_allowed_only_marked_methods_answer_an_assistant_and_only_while_its_person_agrees()
    {
        await using var scene = await AssistantScene.EmptyAsync(fixture);
        using var client = await scene.AssistantAsync(fixture);
        foreach (var make in new Func<MethodDescriptor, HttpRequestMessage>[] { Rest, Grpc })
        {
            Assert.Equal([Records], await AnswersAsync(client, make, HttpStatusCode.Forbidden));
            await scene.AllowAsync(scene.Sam);
            Assert.Equal([Records], await AnswersAsync(client, make, HttpStatusCode.Forbidden));
            await scene.AllowAsync(scene.Home.Client);
            Assert.Equal(Marked.Concat(Changing).Append(Records).Order(StringComparer.Ordinal), await AnswersAsync(client, make, HttpStatusCode.Forbidden));
            await scene.StopAsync(scene.Sam);
            Assert.Equal(Marked.Concat(Changing).Append(Records).Order(StringComparer.Ordinal), await AnswersAsync(client, make, HttpStatusCode.Forbidden));
            await scene.StopAsync(scene.Home.Client);
            Assert.Equal([Records], await AnswersAsync(client, make, HttpStatusCode.Forbidden));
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
        Assert.Equal([Records], With<AssistantRecordsAttribute>());
        Assert.Equal(["CategoryService/CountRuleMatches"], With<OnlyForTheQuestionAttribute>());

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

    /// <summary>How many payments have a text would let an assistant guess at descriptions. Its token is refused, with the front's word for any method, whatever it sends beside it.</summary>
    [Fact]
    public async Task An_assistants_token_is_not_told_how_many_payments_match()
    {
        await using var scene = await AssistantScene.CreateAsync(fixture);
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);
        var question = scene.Host.Services.GetRequiredService<RuleQuestion>();
        var token = assistant.DefaultRequestHeaders.Authorization!.Parameter!;

        // None, one it made up, one for another text, and one for somebody else's token.
        foreach (var word in new[] { null, "zqdescription", question.Word("zqd", token), question.Word("zqdescription", await fixture.AssistantTokenAsync(scene.SamSubject)) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await CountAsync("zqdescription", word)).Status);
        }

        // The question's own, once someone is asked. The number then stays, so that its changing says nothing.
        foreach (var (text, count) in new[] { ("zqdescription", 3), ("ZQDESCRIPTION   Shop", 1), ("nowhere", 0), ("%", 0), ("_", 0) })
        {
            Assert.Equal((HttpStatusCode.OK, count), await CountAsync(text, question.Word(text, token)));
        }

        await scene.Home.SpendAsync(scene.Everyday, Household.Day(2026, 12, 23), -1_00, "ZQDESCRIPTION again");
        // Nor does it go with a restart: it's kept as a number and a hash, renewed by each question, and cleaned away after.
        var kept = await RuleCountsAsync();
        Assert.Equal([0, 0, 0, 1, 3], kept.Select(c => c.Count).Order());
        Assert.All(kept, c => Assert.InRange(c.Until, DateTimeOffset.UtcNow.AddHours(2.9), DateTimeOffset.UtcNow.AddHours(3)));
        await fixture.WithDatabaseAsync(db => db.RuleCounts.ExecuteUpdateAsync(s => s.SetProperty(c => c.Until, DateTimeOffset.UtcNow.AddMinutes(5)), Ct), scene.Host);
        Assert.Equal((HttpStatusCode.OK, 3), await CountAsync("zqdescription", question.Word("zqdescription", token)));
        Assert.Equal(4, (await scene.Home.PostAsync<CountRuleMatchesResponse>("/prospera/v1/rules:count", new CountRuleMatchesRequest { Text = "zqdescription" })).Count);
        await Server.Assistant.AssistantCallCleaner.CleanAsync(scene.Host.Services, Ct);
        kept = await RuleCountsAsync();
        Assert.Equal((5, 1), (kept.Count, kept.Count(c => c.Until > DateTimeOffset.UtcNow.AddHours(2.9))));
        // Only once no question can be waiting with it is it counted again.
        await fixture.WithDatabaseAsync(db => db.RuleCounts.ExecuteUpdateAsync(s => s.SetProperty(c => c.Until, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct), scene.Host);
        Assert.Equal((HttpStatusCode.OK, 4), await CountAsync("zqdescription", question.Word("zqdescription", token)));
        await Server.Assistant.AssistantCallCleaner.CleanAsync(scene.Host.Services, Ct);
        Assert.Equal(4, Assert.Single(await RuleCountsAsync()).Count);
        await scene.StopAsync(scene.Home.Client);
        Assert.Equal(HttpStatusCode.Forbidden, (await CountAsync("zqdescription", question.Word("zqdescription", token))).Status);

        Task<List<Server.Data.RuleCountEntity>> RuleCountsAsync() => fixture.WithDatabaseAsync(db => db.RuleCounts.AsNoTracking().ToListAsync(Ct), scene.Host);

        async Task<(HttpStatusCode Status, int Count)> CountAsync(string text, string? word)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/prospera/v1/rules:count") { Content = new StringContent(JsonSerializer.Serialize(new { text }), Encoding.UTF8, "application/json") };
            if (word is not null) request.Headers.Add(RuleQuestion.Header, word);
            using var answer = await assistant.SendAsync(request, Ct);
            var body = await answer.Content.ReadAsStringAsync(Ct);
            return (answer.StatusCode, answer.IsSuccessStatusCode ? CountRuleMatchesResponse.Parser.ParseJson(body).Count : 0);
        }
    }

    [Fact]
    public async Task Only_an_assistants_calls_are_written_down()
    {
        await using var scene = await AssistantScene.EmptyAsync(fixture);
        using var assistant = await scene.AssistantAsync(fixture);
        var asked = new RecordAssistantCallRequest { Tool = "list_goals", Rows = 4 };

        await scene.Home.Client.CallRawAsync(HttpMethod.Post, "/prospera/v1/assistant/calls", asked).AssertRefusedAsync(global::Grpc.Core.StatusCode.PermissionDenied);
        await assistant.CallRawAsync(HttpMethod.Post, "/prospera/v1/assistant/calls", new RecordAssistantCallRequest { Tool = "pay_me" }).AssertRefusedAsync(global::Grpc.Core.StatusCode.InvalidArgument);
        Assert.Equal(AssistantVerdict.NotAgreed, (await assistant.CallAsync<RecordAssistantCallResponse>(HttpMethod.Post, "/prospera/v1/assistant/calls", asked)).Verdict);
        await scene.BothAllowAsync();
        // Without a word of whose records it's from, an answer isn't given.
        Assert.Equal(AssistantVerdict.Changed, (await assistant.CallAsync<RecordAssistantCallResponse>(HttpMethod.Post, "/prospera/v1/assistant/calls", asked)).Verdict);
        using (var read = await assistant.GetAsync("/prospera/v1/accounts", Ct)) asked.Seen.Add(Assert.Single(read.Headers.GetValues(Server.Assistant.AssistantAgreements.SeenHeader)));
        Assert.Equal(AssistantVerdict.Give, (await assistant.CallAsync<RecordAssistantCallResponse>(HttpMethod.Post, "/prospera/v1/assistant/calls", asked)).Verdict);

        var calls = (await scene.Home.GetAsync<ListAssistantCallsResponse>("/prospera/v1/assistant/calls")).Calls;
        Assert.Equal([(4, false), (0, true), (0, true)], calls.Select(c => (c.Rows, c.Refused)));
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
