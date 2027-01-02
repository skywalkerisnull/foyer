using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>
/// Foyer's own assistants (ADR-0006) and Prospera, in one container and in two. Its tools answer once their person let one in and agrees in Prospera; search and "Needs a look" tell it nothing.
/// What a tool could call is held in Prospera's own API too: a marked method, and nothing else. The few that change something need their person's permission as well.
/// </summary>
[Collection(ArrangementCollection.Name)]
public class FoyerAssistantTests(Services services)
{
    private const string Word = "ZQGROC";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>Marked, so a tool may call them.</summary>
    private static readonly (HttpMethod Verb, string Path, string Rpc)[] Marked =
        [(HttpMethod.Get, "people", "ListPeople"), (HttpMethod.Get, "accounts", "ListAccounts"), (HttpMethod.Get, "net-worth", "GetNetWorth"), (HttpMethod.Get, "scenarios", "ListScenarios"),
            (HttpMethod.Get, "categories", "ListCategories")];

    /// <summary>Never for an assistant, whatever its tool names.</summary>
    private static readonly (HttpMethod Verb, string Path, string Rpc)[] Unmarked =
    [
        (HttpMethod.Get, "me", "GetMe"), (HttpMethod.Post, "me:link", "LinkMe"), (HttpMethod.Post, "people", "CreatePerson"), (HttpMethod.Get, "assistant", "GetAssistantAccess"),
        (HttpMethod.Post, "assistant:allow", "AllowAssistant"), (HttpMethod.Post, "assistant:stop", "StopAssistant"), (HttpMethod.Get, "transactions", "ListTransactions"),
        (HttpMethod.Post, "search", "Search"), (HttpMethod.Get, "rules", "ListRules"), (HttpMethod.Post, "rules:apply", "ApplyRules"), (HttpMethod.Post, "rules:count", "CountRuleMatches"), (HttpMethod.Get, "changes", "ListChanges"), (HttpMethod.Get, "imports", "ListImports"),
    ];

    /// <summary>
    /// With Foyer's own accounts, where Prospera asks "Is it still you?" (docs/design/accounts.md). Whoever lets an assistant read it has to show who they are. After that the assistant isn't asked, and it's ended where it's listed.
    /// Foyer gives an assistant no token of its own yet (step 9), so here the mock provider does, and only the asking is as with own accounts.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whoever_lets_one_read_the_money_shows_first_who_they_are(bool split)
    {
        var shown = DateTimeOffset.UtcNow;
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], s =>
        {
            s.OpenProsperaToAdults();
            var own = new ConfigurationBuilder().AddInMemoryCollection([new("Auth:Own", "true")]).Build();
            s.AddSingleton(sp => new Foyer.Host.Auth.Freshness(own, sp.GetRequiredService<Foyer.OwnCall>(), TimeProvider.System));
            s.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt =>
            {
                var before = jwt.Events.OnTokenValidated;
                jwt.Events.OnTokenValidated = async context =>
                {
                    await before(context);
                    if (context.Principal?.Identity is ClaimsIdentity who && context.Result?.Failure is null && !Foyer.Roles.IsAssistant(context.Principal))
                    {
                        foreach (var said in who.FindAll("auth_time").ToList()) who.RemoveClaim(said);
                        who.AddClaim(new("auth_time", shown.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    }
                };
            });
        });
        using var person = await SetUpAsync(foyer);
        await using var helper = await ConnectAsync(foyer);

        // An hour ago is enough to look oneself, and not to let anything in.
        shown = DateTimeOffset.UtcNow.AddHours(-1);
        await SayAsync(helper, "ask_for_access", new() { ["part"] = "prospera", ["change"] = false });
        var id = Assert.Single((await person.GetFromJsonAsync<JsonElement>("/v1/assistant-asks", Ct)).GetProperty("asks").EnumerateArray()).GetProperty("id").GetString();
        await AsksAsync($"/v1/assistant-asks/{id}:answer", new { yes = true, lookOnly = true, hours = 1 });
        await AsksAsync("/prospera/v1/assistant:allow", new { });
        Assert.True((await helper.CallToolAsync("list_accounts", cancellationToken: Ct)).IsError);

        shown = DateTimeOffset.UtcNow;
        using (var yes = await person.PostAsJsonAsync($"/v1/assistant-asks/{id}:answer", new { yes = true, lookOnly = true, hours = 1 }, Ct)) yes.EnsureSuccessStatusCode();
        // In Foyer alone isn't enough.
        Assert.True((await helper.CallToolAsync("list_accounts", cancellationToken: Ct)).IsError);
        await AgreeAsync(person);

        // The next day the person is asked as they open it, and the assistant goes on.
        shown = DateTimeOffset.UtcNow.AddHours(-13);
        using (var mine = await person.GetAsync("/prospera/v1/accounts", Ct)) Assert.Contains("insufficient_user_authentication", mine.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Contains("ZQGROC Everyday", await SayAsync(helper, "list_accounts"), StringComparison.Ordinal);
        Assert.True((await helper.CallToolAsync("add_category", new Dictionary<string, object?> { ["name"] = "Pets", ["group"] = "Animals", ["kind"] = "spending" }, cancellationToken: Ct)).IsError);

        // Listed, and ended there.
        var listed = (await person.GetFromJsonAsync<JsonElement>("/v1/assistants", Ct)).GetProperty("assistants").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "helper");
        Assert.Equal("prospera", Assert.Single(listed.GetProperty("grants").EnumerateArray()).GetProperty("part").GetString());
        using (var end = await person.PostAsJsonAsync("/v1/assistants/helper:remove", new { part = "prospera" }, Ct)) end.EnsureSuccessStatusCode();
        Assert.True((await helper.CallToolAsync("list_accounts", cancellationToken: Ct)).IsError);

        async Task AsksAsync(string path, object body)
        {
            using var answer = await person.PostAsJsonAsync(path, body, Ct);
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, answer.StatusCode));
            Assert.Contains("insufficient_user_authentication", answer.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>In two containers the tools run where Prospera's database isn't.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Its_tools_answer_once_their_person_agrees(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var person = await SetUpAsync(foyer);
        await using var helper = await ConnectAsync(foyer);

        Assert.DoesNotContain(await helper.ListToolsAsync(cancellationToken: Ct), t => t.Name == "list_accounts");
        await RefusedAsync("list_accounts", "haven't let you", []);
        await LetAsync(helper, person);
        await RefusedAsync("list_accounts", "You haven't let AI assistants in", []);
        await RefusedAsync("add_category", "You haven't let AI assistants in", Pets());
        await RefusedAsync("add_rule", "You haven't let AI assistants in", new() { ["text"] = Word, ["category"] = Guid.NewGuid().ToString() });
        await AgreeAsync(person);

        var accounts = await SayAsync(helper, "list_accounts");
        Assert.Contains("\"name\":\"ZQGROC Everyday\"", accounts, StringComparison.Ordinal);
        Assert.DoesNotContain("Harbour Bank", accounts, StringComparison.Ordinal);
        Assert.DoesNotContain("4821", accounts.WithoutIds(), StringComparison.Ordinal);
        foreach (var tool in (string[])["get_overview", "get_budget", "list_goals", "get_net_worth", "get_forecast", "list_what_ifs", "list_categories"])
        {
            Assert.DoesNotContain("ZQGROC CORNER", await SayAsync(helper, tool), StringComparison.Ordinal);
        }

        var id = JsonDocument.Parse(await SayAsync(helper, "add_category", Pets())).RootElement.GetProperty("id").GetString();
        var held = await SayAsync(helper, "add_rule", new() { ["text"] = Word, ["category"] = id });
        Assert.Contains("1 payment already here matches.", Assert.Single(await AssistantDoor.AnswerAsync(person)), StringComparison.Ordinal);
        Assert.Contains("new payments only", await SayAsync(helper, "check_on_call", new() { ["callId"] = held.Split('"')[1] }), StringComparison.Ordinal);
        Assert.Contains((await person.CallAsync<ListChangesResponse>(HttpMethod.Get, "/prospera/v1/changes")).Changes, c => c.RecordType == "rule" && c.Fields.Any(f => f.Field == "assistant" && f.NewValue == "Helper"));

        // Someone who has never signed in can't agree, so theirs is left out and the answer says so. In two containers that comes back in a header.
        Assert.DoesNotContain("covers", accounts, StringComparison.Ordinal);
        var sam = await person.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        Assert.StartsWith("{\"covers\":\"Not the whole household: Sam hasn't let AI assistants in.", await SayAsync(helper, "list_accounts"), StringComparison.Ordinal);
        await person.CallAsync<DeletePersonResponse>(HttpMethod.Delete, $"/prospera/v1/people/{sam.Id}");
        await SayAsync(helper, "list_accounts");

        var calls = (await person.CallAsync<ListAssistantCallsResponse>(HttpMethod.Get, "/prospera/v1/assistant/calls")).Calls;
        Assert.Equal([false, false, false, true], calls.Where(c => c.Tool == "list_accounts").Select(c => c.Refused));
        Assert.Equal([false, true], calls.Where(c => c.Tool == "add_rule").Select(c => c.Refused));

        async Task RefusedAsync(string tool, string why, Dictionary<string, object?> with)
        {
            var said = await helper.CallToolAsync(tool, with, cancellationToken: Ct);
            Assert.True(said.IsError == true, tool);
            Assert.Contains(why, string.Concat(said.Content.OfType<TextContentBlock>().Select(c => c.Text)), StringComparison.Ordinal);
        }

        static Dictionary<string, object?> Pets() => new() { ["name"] = "Pets", ["group"] = "Animals", ["kind"] = "spending" };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_and_needs_a_look_tell_one_nothing_approved_or_not(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var person = await SetUpAsync(foyer);
        await AgreeAsync(person);
        await using var helper = await ConnectAsync(foyer);

        Assert.DoesNotContain("Prospera", helper.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        await ToldNothingAsync(helper);
        await RefusedOutsideToolsAsync(foyer);

        await LetAsync(helper, person);
        await ToldNothingAsync(helper);
        await RefusedOutsideToolsAsync(foyer);
        // Which is not because there is nothing.
        using var found = await person.PostAsJsonAsync("/prospera/_parts/search", new { q = Word }, Ct);
        Assert.Contains(Word, await found.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_api_answers_one_only_on_marked_methods_and_only_while_its_person_agrees(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var person = await SetUpAsync(foyer);
        await using (var helper = await ConnectAsync(foyer)) await LetAsync(helper, person);
        using var token = await foyer.AssistantAsync("parent");

        await AnswersAsync("nobody has agreed", HttpStatusCode.Forbidden);
        await AgreeAsync(person);
        await AnswersAsync("they agree", HttpStatusCode.OK);
        // The proof is for the one method.
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(foyer, token, HttpMethod.Get, "accounts", "ListPeople"));

        await person.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        await AnswersAsync("someone else hasn't", HttpStatusCode.OK);
        using var stopped = await person.PostAsJsonAsync("/prospera/v1/assistant:stop", new { }, Ct);
        stopped.EnsureSuccessStatusCode();
        await AnswersAsync("it was withdrawn", HttpStatusCode.Forbidden);

        async Task AnswersAsync(string when, HttpStatusCode marked)
        {
            var wrong = new List<string>();
            foreach (var (calls, expected) in new[] { (Marked, marked), (Unmarked, HttpStatusCode.Forbidden) })
            {
                foreach (var (verb, path, rpc) in calls)
                {
                    var got = await CallAsync(foyer, token, verb, path, rpc);
                    if (got != expected) wrong.Add($"{when}: {rpc} {(int)got}");
                }
            }

            Assert.Empty(wrong);
        }
    }

    /// <summary>The smaller of two (ADR-0007): an assistant changes a category only while its person may change records.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_changes_only_what_its_person_may(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var person = await SetUpAsync(foyer);
        await using (var helper = await ConnectAsync(foyer)) await LetAsync(helper, person);
        using var token = await foyer.AssistantAsync("parent");

        Assert.Equal(HttpStatusCode.Forbidden, await AddAsync()); // nobody has agreed
        await AgreeAsync(person);
        Assert.Equal(HttpStatusCode.BadRequest, await AddAsync()); // let in, and it has no name

        await MayChangeAsync(false);
        Assert.Equal(HttpStatusCode.Forbidden, await AddAsync());
        Assert.Equal(HttpStatusCode.OK, await CallAsync(foyer, token, HttpMethod.Get, "categories", "ListCategories"));
        await MayChangeAsync(true);
        Assert.Equal(HttpStatusCode.BadRequest, await AddAsync());
        // Nor one its tool didn't name.
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(foyer, token, HttpMethod.Post, "categories", "ListCategories"));

        Task<HttpStatusCode> AddAsync() => CallAsync(foyer, token, HttpMethod.Post, "categories", "CreateCategory");

        async Task MayChangeAsync(bool may)
        {
            var id = Assert.Single((await person.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray()).GetProperty("id").GetString();
            (await person.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { [ProsperaPolicies.Change] = may } }, Ct)).EnsureSuccessStatusCode();
            await Arrangement.SettleAsync();
        }
    }

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()],
        s => s.OpenProsperaToAdults());

    /// <summary>One person, with an account and a purchase that has no category.</summary>
    private static async Task<HttpClient> SetUpAsync(Arrangement foyer)
    {
        var api = await foyer.ApiAsync("parent");
        (await api.GetAsync("/v1/assistants", Ct)).EnsureSuccessStatusCode();
        var alex = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
        var home = new Household { Client = api, Alex = alex, Sam = alex };
        var request = home.NewAccount(opening: 100_00);
        (request.Name, request.Institution, request.LastFour) = ("ZQGROC Everyday", "Harbour Bank", "4821");
        var account = await home.AddAsync(request);
        await home.SpendAsync(account, Household.Day(2026, 12, 1), -12_00, "ZQGROC CORNER");
        return api;
    }

    private static async Task AgreeAsync(HttpClient person)
    {
        using var agreed = await person.PostAsJsonAsync("/prospera/v1/assistant:allow", new { }, Ct);
        Assert.Equal(HttpStatusCode.OK, agreed.StatusCode);
    }

    private static async Task<McpClient> ConnectAsync(Arrangement foyer, string client = "helper") => await McpClient.CreateAsync(new HttpClientTransport(
        new HttpClientTransportOptions { Endpoint = new Uri(foyer.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await foyer.AssistantAsync("parent", client), ownsHttpClient: true), cancellationToken: Ct);

    /// <summary>It asks for as much as there is, and its person says yes.</summary>
    private static async Task LetAsync(McpClient assistant, HttpClient person)
    {
        await SayAsync(assistant, "ask_for_access", new() { ["part"] = "prospera", ["change"] = true });
        var asks = await person.GetFromJsonAsync<JsonElement>("/v1/assistant-asks", Ct);
        var id = Assert.Single(asks.GetProperty("asks").EnumerateArray()).GetProperty("id").GetString();
        using var yes = await person.PostAsJsonAsync($"/v1/assistant-asks/{id}:answer", new { yes = true, lookOnly = false, hours = 1 }, Ct);
        yes.EnsureSuccessStatusCode();
    }

    private static async Task<string> SayAsync(McpClient assistant, string tool, Dictionary<string, object?>? with = null)
    {
        var said = await assistant.CallToolAsync(tool, with, cancellationToken: Ct);
        var text = string.Concat(said.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.False(said.IsError == true, text);
        return text;
    }

    private static Task<string> SearchAsync(McpClient assistant, string words) => SayAsync(assistant, "search_foyer", new() { ["words"] = words });

    private static async Task<(string Found, string Look)> AskAsync(McpClient assistant) => (await SearchAsync(assistant, Word), await SayAsync(assistant, "needs_a_look"));

    private static async Task ToldNothingAsync(McpClient assistant)
    {
        var (found, look) = await AskAsync(assistant);
        foreach (var text in (string[])[found, look])
        {
            Assert.DoesNotContain("/prospera/", text, StringComparison.Ordinal);
            Assert.DoesNotContain(Word, text, StringComparison.Ordinal);
        }
    }

    private static async Task RefusedOutsideToolsAsync(Arrangement foyer)
    {
        using var token = await foyer.AssistantAsync("parent");
        foreach (var path in (string[])["/prospera/v1/people", "/prospera/v1/accounts", "/prospera/v1/net-worth", "/prospera/_parts/attention"])
        {
            using var answer = await token.GetAsync(path, Ct);
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, answer.StatusCode));
        }

        using var change = await token.PostAsJsonAsync("/prospera/v1/people", new { display_name = "Robin" }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
    }

    private static async Task<HttpStatusCode> CallAsync(Arrangement foyer, HttpClient token, HttpMethod method, string path, string rpc)
    {
        using var request = new HttpRequestMessage(method, "/prospera/v1/" + path);
        request.Headers.Add(Foyer.AssistantCall.Header, AssistantDoor.Proof(foyer.Front.Services, token.DefaultRequestHeaders.Authorization!.Parameter!, rpc));
        if (method == HttpMethod.Post) request.Content = JsonContent.Create(new { });
        using var answer = await token.SendAsync(request, Ct);
        return answer.StatusCode;
    }
}
