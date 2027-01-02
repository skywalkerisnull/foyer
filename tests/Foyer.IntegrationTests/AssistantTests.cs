using System.Net.Http.Json;
using System.Text.Json;
using System.Net;
using System.Reflection;
using System.Text;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Foyer.IntegrationTests;

/// <summary>Every part's tools at one address, whichever container the part is in, and only for those who can open it.</summary>
public class AssistantTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly string[] Always = ["around_the_house", "ask_for_access", "check_on_call", "find_tools", "my_access", "needs_a_look", "search_foyer", "use_tool"];
    public static TheoryData<bool> Both => [false, true];

    internal static async Task<McpClient> ConnectAsync(Arrangement foyer, string role, string client = "helper") => await McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(foyer.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await foyer.AssistantAsync(role, client), ownsHttpClient: true), cancellationToken: Ct);

    private static async Task<string[]> NamesAsync(McpClient client) => [.. (await client.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order()];

    private static async Task<(bool Failed, string Text)> CallAsync(McpClient client, string tool, Dictionary<string, object?>? with = null)
    {
        var result = await client.CallToolAsync(tool, with, cancellationToken: Ct);
        return (result.IsError == true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    private static async Task<JsonElement> ReadAsync(HttpClient api, string path) => await api.GetFromJsonAsync<JsonElement>(path, Ct);

    /// <summary>The person's answer to whatever is waiting.</summary>
    private static async Task<HttpResponseMessage> AnswerAsync(HttpClient person, bool yes = true, bool lookOnly = false, int hours = 1)
    {
        var ask = (await ReadAsync(person, "/v1/assistant-asks")).GetProperty("asks").EnumerateArray().Last();
        return await person.PostAsJsonAsync($"/v1/assistant-asks/{ask.GetProperty("id").GetString()}:answer", new { yes, lookOnly, hours }, Ct);
    }

    internal static async Task LetAsync(McpClient assistant, HttpClient person, string part, bool change)
    {
        Assert.StartsWith("Asked.", (await CallAsync(assistant, "ask_for_access", new() { ["part"] = part, ["change"] = change })).Text);
        (await AnswerAsync(person)).EnsureSuccessStatusCode();
    }

    /// <summary>What's left out or can't be read is said without a word of what was sent, and counts as a call that failed. It asks its person nothing.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public async Task Arguments_that_cant_be_read_are_said_and_nothing_is_asked_or_done(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "alpha", true);

        foreach (var tool in (string[])["add_note", "shout", "maybe"])
        {
            Assert.Equal((true, "The arguments can't be read. Check them against the tool's description."), await CallAsync(helper, tool, new() { ["txet"] = "ZQTYPED" }));
            Assert.Equal((true, "The arguments can't be read. Check them against the tool's description."), await CallAsync(helper, "use_tool", new() { ["name"] = tool, ["arguments"] = new { } }));
        }

        Assert.Equal((true, "The arguments can't be read. Check them against the tool's description."), await CallAsync(helper, "add_note", new() { ["text"] = new[] { "ZQTYPED" } }));
        var waiting = await ReadAsync(person, "/v1/assistant-asks");
        Assert.True(!waiting.TryGetProperty("asks", out var asks) || asks.GetArrayLength() == 0);
        Assert.Equal((false, "Buy eggs"), await CallAsync(helper, "add_note", new() { ["text"] = "Buy eggs" }));
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_call_that_is_too_long_is_turned_away(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        using var helper = await foyer.AssistantAsync("parent");
        helper.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");

        Assert.Equal(HttpStatusCode.OK, await SendAsync(1 << 20, false));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await SendAsync((1 << 20) + 1, false));
        Assert.Equal(HttpStatusCode.OK, await SendAsync((1 << 20) - 4096, true));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await SendAsync((1 << 20) + 1, true));

        async Task<HttpStatusCode> SendAsync(int bytes, bool chunked)
        {
            const string Start = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"search_foyer","arguments":{"words":" """, End = "\"}}}";
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(Start + new string('a', bytes - Start.Length - End.Length) + End, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.TransferEncodingChunked = chunked;
            using var answer = await helper.SendAsync(request, Ct);
            return answer.StatusCode;
        }
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task An_assistant_starts_with_nothing_and_is_let_in_part_by_part(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        Assert.Equal(Always, await NamesAsync(helper));
        Assert.DoesNotContain("Alpha is about", helper.ServerInstructions);
        Assert.Contains("alpha: Alpha (Meals). Not allowed yet.", (await CallAsync(helper, "my_access")).Text);
        Assert.Contains("ask_for_access with part \"alpha\" and change true", (await CallAsync(helper, "add_note", new() { ["text"] = "No" })).Text);
        // Nothing's found in, or waiting from, what it hasn't been let see.
        Assert.DoesNotContain("Roast chicken", (await CallAsync(helper, "search_foyer", new() { ["words"] = "chicken" })).Text);
        Assert.DoesNotContain("Home insurance", (await CallAsync(helper, "needs_a_look")).Text);

        // Asked twice is one question, and asking gives it nothing.
        Assert.Contains("/assistants", (await CallAsync(helper, "ask_for_access", new() { ["part"] = "alpha", ["change"] = true })).Text);
        await CallAsync(helper, "ask_for_access", new() { ["part"] = "alpha", ["change"] = true });
        var ask = Assert.Single((await ReadAsync(person, "/v1/assistant-asks")).GetProperty("asks").EnumerateArray());
        Assert.Equal(("Helper", "Alpha", true), (ask.GetProperty("assistantName").GetString(), ask.GetProperty("partName").GetString(), ask.GetProperty("change").GetBoolean()));
        Assert.True((await CallAsync(helper, "add_note", new() { ["text"] = "No" })).Failed);

        // Let look, and no more.
        (await AnswerAsync(person, lookOnly: true)).EnsureSuccessStatusCode();
        Assert.Contains("Roast chicken", (await CallAsync(helper, "search_foyer", new() { ["words"] = "chicken" })).Text);
        Assert.True((await CallAsync(helper, "add_note", new() { ["text"] = "No" })).Failed);
        await LetAsync(helper, person, "alpha", true);
        Assert.Equal((false, "Buy eggs"), await CallAsync(helper, "add_note", new() { ["text"] = "Buy eggs" }));
        // The same through the tool for those not in its list yet.
        Assert.Equal((false, "Buy eggs, Buy milk"), await CallAsync(helper, "use_tool", new() { ["name"] = "add_note", ["arguments"] = new Dictionary<string, object?> { ["text"] = "Buy milk" } }));
        Assert.Contains("add_note", await NamesAsync(helper));
        Assert.DoesNotContain("count_costs", await NamesAsync(helper));
        Assert.Contains("\"name\":\"count_costs\",\"part\":\"beta\",\"allowed\":false", (await CallAsync(helper, "find_tools", new() { ["words"] = "costs" })).Text);

        // Another assistant of theirs has none of it, and it's taken back from the next call.
        await using var other = await ConnectAsync(foyer, "parent", "other");
        Assert.True((await CallAsync(other, "add_note", new() { ["text"] = "No" })).Failed);
        (await person.PostAsJsonAsync("/v1/assistants/helper:remove", new { part = "alpha" }, Ct)).EnsureSuccessStatusCode();
        Assert.True((await CallAsync(helper, "add_note", new() { ["text"] = "No" })).Failed);

        var acts = (await ReadAsync(person, "/v1/assistant-activity")).GetProperty("acts").EnumerateArray().Select(a => (a.GetProperty("tool").GetString(), a.GetProperty("outcome").GetString())).ToList();
        Assert.Equal(("Add a note", "ASSISTANT_OUTCOME_REFUSED"), acts[0]);
        // Looking a lot doesn't push what it changed off the page.
        Assert.DoesNotContain(acts, a => a.Item1 == "Search everything");
        var looks = await ReadAsync(person, "/v1/assistant-activity?looks=true&page_size=1");
        Assert.Equal("Search everything", looks.GetProperty("acts")[0].GetProperty("tool").GetString());
        Assert.NotEqual(looks.GetProperty("acts")[0].GetProperty("at").GetString(), (await ReadAsync(person, $"/v1/assistant-activity?looks=true&page_size=1&page_token={looks.GetProperty("nextPageToken").GetString()}")).GetProperty("acts")[0].GetProperty("at").GetString());
        Assert.Contains(("Add a note", "ASSISTANT_OUTCOME_DONE"), acts);
        Assert.DoesNotContain("Buy eggs", (await ReadAsync(person, "/v1/assistant-activity")).GetRawText());
    }

    /// <summary>The token is the assistant's to hold, so what it can do outside its tools is what matters.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public async Task Its_token_is_no_use_outside_its_tools(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "alpha", true);
        await LetAsync(helper, person, "beta", true);
        using var token = await foyer.AssistantAsync("parent");
        foreach (var path in (string[])["/v1/people", "/v1/me/access", "/v1/assistant-asks", "/v1/assistants", "/v1/parts", "/alpha/v1/notes", "/beta/v1/costs", "/beta/_parts/attention"])
        {
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, (await token.GetAsync(path, Ct)).StatusCode));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await token.PostAsJsonAsync($"/v1/assistant-asks/{Guid.NewGuid()}:answer", new { yes = true }, Ct)).StatusCode);
        token.DefaultRequestHeaders.Add(AssistantCall.Header, "made-up");
        Assert.Equal(HttpStatusCode.Unauthorized, (await token.GetAsync("/alpha/v1/notes", Ct)).StatusCode);
        // A tool can't call what it doesn't name, whatever it's been let do.
        Assert.True((await CallAsync(helper, "careless")).Failed);
        Assert.DoesNotContain("careless", await person.GetStringAsync("/alpha/v1/notes", Ct));
        // An ordinary token isn't an assistant's.
        using var body = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Forbidden, (await person.PostAsync("/mcp", body, Ct)).StatusCode);
    }

    [Fact]
    public async Task It_never_has_more_than_its_person_or_a_part_thats_off()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await ReadAsync(child, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "child");
        Assert.DoesNotContain("beta", (await CallAsync(helper, "my_access")).Text);
        Assert.Equal((true, "There's no such part: check my_access."), await CallAsync(helper, "ask_for_access", new() { ["part"] = "beta" }));
        Assert.Equal((true, "Unknown tool: 'count_costs'"), await CallAsync(helper, "count_costs"));
        Assert.Equal((true, "Unknown tool: 'count_costs'"), await CallAsync(helper, "use_tool", new() { ["name"] = "count_costs" }));

        await LetAsync(helper, child, "alpha", true);
        Assert.False((await CallAsync(helper, "add_note", new() { ["text"] = "Hi" })).Failed);
        // Taken from the person, it's taken from the assistant.
        var id = (await ReadAsync(child, "/v1/people/me/access")).GetProperty("personId").GetString();
        (await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.notes"] = false } }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.True((await CallAsync(helper, "add_note", new() { ["text"] = "Hi" })).Failed);
        (await parent.PutAsJsonAsync("/v1/parts/alpha", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal((true, "Unknown tool: 'add_note'"), await CallAsync(helper, "add_note", new() { ["text"] = "Hi" }));
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_call_that_asks_first_waits_for_a_yes_and_runs_once(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "alpha", true);
        async Task<string> HoldAsync(string text) => System.Text.RegularExpressions.Regex.Match((await CallAsync(helper, "shout", new() { ["text"] = text })).Text, "callId \"([^\"]+)\"").Groups[1].Value;
        async Task<string> CheckAsync(string id, McpClient? by = null) => (await CallAsync(by ?? helper, "check_on_call", new() { ["callId"] = id })).Text;

        var call = await HoldAsync("dinner");
        Assert.Equal("Shout “dinner” after 0 notes.\nText: “dinner”", (await ReadAsync(person, "/v1/assistant-asks")).GetProperty("asks")[0].GetProperty("says").GetString());
        Assert.StartsWith("Still waiting", await CheckAsync(call));
        Assert.Equal("[]", await person.GetStringAsync("/alpha/v1/notes", Ct));
        // Nobody else's to answer or to ask after.
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.NotFound, (await child.PostAsJsonAsync($"/v1/assistant-asks/{call}:answer", new { yes = true }, Ct)).StatusCode);
        await using var other = await ConnectAsync(foyer, "parent", "other");
        Assert.Equal("There's no such call.", await CheckAsync(call, other));

        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        // At once, twice: one of them does it.
        var both = await Task.WhenAll(CheckAsync(call), CheckAsync(call));
        Assert.Single(both, "Shouted.");
        Assert.StartsWith("That call has run already", await CheckAsync(call));
        Assert.Equal("[\"DINNER\"]", await person.GetStringAsync("/alpha/v1/notes", Ct));

        // The house has changed between their yes and the call: what they agreed to isn't what it would do, so they're asked again.
        call = await HoldAsync("supper");
        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        (await person.PostAsJsonAsync("/alpha/v1/notes", "Another", Ct)).EnsureSuccessStatusCode();
        var changed = await CheckAsync(call);
        Assert.Contains("has changed since they said yes, so it wasn't done. Held:", changed);
        Assert.DoesNotContain("SUPPER", await person.GetStringAsync("/alpha/v1/notes", Ct));
        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        Assert.Equal("Shouted.", await CheckAsync(System.Text.RegularExpressions.Regex.Match(changed, "callId \"([^\"]+)\"").Groups[1].Value));

        call = await HoldAsync("again");
        (await AnswerAsync(person, yes: false)).EnsureSuccessStatusCode();
        Assert.StartsWith("They said no", await CheckAsync(call));
        Assert.Equal(HttpStatusCode.BadRequest, (await person.PostAsJsonAsync($"/v1/assistant-asks/{call}:answer", new { yes = true }, Ct)).StatusCode);

        // Said yes to, then everything taken back.
        call = await HoldAsync("later");
        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        (await person.PostAsJsonAsync("/v1/assistants/helper:remove", new { }, Ct)).EnsureSuccessStatusCode();
        Assert.StartsWith("They said no", await CheckAsync(call));

        // What it was is gone once it's over, and was never readable in the database.
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var left = data.CreateCommand("SELECT count(*) FROM home.assistant_asks WHERE arguments IS NOT NULL OR says IS NOT NULL");
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }

    /// <summary>A yes to what then didn't work isn't told as done, and one that needn't ask doesn't.</summary>
    [Fact]
    public async Task What_didnt_work_is_said_so_and_some_calls_neednt_ask()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "alpha", true);
        Assert.Equal((false, "Did it."), await CallAsync(helper, "maybe", new() { ["text"] = "ok" }));
        var id = System.Text.RegularExpressions.Regex.Match((await CallAsync(helper, "maybe", new() { ["text"] = "a bad one" })).Text, "callId \"([^\"]+)\"").Groups[1].Value;
        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        Assert.Equal((true, "That didn't work."), await CallAsync(helper, "check_on_call", new() { ["callId"] = id }));
        Assert.Contains("it didn't work", (await CallAsync(helper, "check_on_call", new() { ["callId"] = id })).Text);
    }

    [Fact]
    public async Task Nobody_is_worn_down_by_asking()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var person = await foyer.ApiAsync("parent");
        (await person.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://push.example.com/a", p256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM", auth = "tBHItJI5svbpez7KI4CCXg", label = "Phone" }, Ct)).EnsureSuccessStatusCode();
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "alpha", true);
        var asked = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => CallAsync(helper, "shout", new() { ["text"] = $"n{i}" })));
        Assert.Equal(10, asked.Count(a => a.Text.StartsWith("Held:", StringComparison.Ordinal) && a.Text.Contains(" within the hour. ", StringComparison.Ordinal)));
        Assert.Contains(asked, a => a.Text.StartsWith("Too much is waiting", StringComparison.Ordinal));
        Assert.Equal(10, (await ReadAsync(person, "/v1/assistant-asks")).GetProperty("asks").GetArrayLength());
        // One push for all of that.
        Assert.Single(foyer.Pushes.Sent);

        await CallAsync(helper, "ask_for_access", new() { ["part"] = "beta" });
        for (var i = 0; i < 3; i++) (await AnswerAsync(person, yes: false)).EnsureSuccessStatusCode();
        Assert.StartsWith("They've said no several times", (await CallAsync(helper, "shout", new() { ["text"] = "more" })).Text);
    }

    [Fact]
    [Setting("home.asks_waiting"), Setting("home.noes_until_pause"), Setting("home.no_lasts"), Setting("home.ask_lasts"), Setting("home.yes_lasts"), Setting("home.between_asks"), Setting("home.assistant_acts_kept")]
    public async Task How_much_and_how_long_it_may_ask_is_as_whoever_runs_Foyer_says()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:AsksWaiting=5", "--Home:NoesUntilPause=2", "--Home:NoLasts=02:00:00", "--Home:AskLasts=02:00:00", "--Home:YesLasts=00:30:00", "--Home:BetweenAsks=00:10:00", "--Home:AssistantActsKept=100");
        async Task<object?> SqlAsync(string sql)
        {
            await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
            await using var command = data.CreateCommand(sql);
            return await command.ExecuteScalarAsync(Ct);
        }

        using var person = await foyer.ApiAsync("parent");
        (await person.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://push.example.com/a", p256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM", auth = "tBHItJI5svbpez7KI4CCXg" }, Ct)).EnsureSuccessStatusCode();
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "alpha", true);
        var asked = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => CallAsync(helper, "shout", new() { ["text"] = $"n{i}" })));
        Assert.Equal(5, asked.Count(a => a.Text.StartsWith("Held:", StringComparison.Ordinal) && a.Text.Contains(" within 2 hours. ", StringComparison.Ordinal)));
        Assert.Equal(5L, await SqlAsync("SELECT count(*) FROM home.assistant_asks WHERE state = 1 AND runs_out_at BETWEEN now() + interval '119 minutes' AND now() + interval '121 minutes'"));
        Assert.Single(foyer.Pushes.Sent);

        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM home.assistant_asks WHERE runs_out_at BETWEEN now() + interval '29 minutes' AND now() + interval '31 minutes'"));
        // Seven minutes on it isn't told again, as it would be usually; eleven on it is.
        await SqlAsync("UPDATE home.assistant_asks SET asked_at = asked_at - interval '7 minutes'");
        await CallAsync(helper, "shout", new() { ["text"] = "later" });
        Assert.Single(foyer.Pushes.Sent);
        await SqlAsync("UPDATE home.assistant_asks SET asked_at = asked_at - interval '11 minutes'");
        for (var i = 0; i < 2; i++) (await AnswerAsync(person, yes: false)).EnsureSuccessStatusCode();
        // Ninety minutes after two noes it still has to wait.
        await SqlAsync("UPDATE home.assistant_asks SET asked_at = now() - interval '90 minutes'");
        Assert.StartsWith("They've said no several times", (await CallAsync(helper, "shout", new() { ["text"] = "more" })).Text);
        await SqlAsync("UPDATE home.assistant_asks SET asked_at = now() - interval '121 minutes'");
        Assert.StartsWith("Held:", (await CallAsync(helper, "shout", new() { ["text"] = "more" })).Text);
        Assert.Equal(2, foyer.Pushes.Sent.Count);

        // What it did goes after a hundred days, and not after ninety-five.
        await SqlAsync("INSERT INTO home.assistant_acts (person_id, assistant, part, tool, looked, outcome, at) SELECT id, 'helper', 'alpha', 'add_note', false, 1, now() - make_interval(days => d) FROM home.people, unnest(ARRAY[95, 101]) d WHERE subject = 'test-parent'");
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Foyer.Host.Assistants.AssistantStore>().TidyAsync(Ct);
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM home.assistant_acts WHERE at < now() - interval '90 days'"));
        Assert.Contains("kept for 100 days", await (await foyer.SignInAsync("alex")).GetStringAsync("/assistants", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Access_needs_a_length_and_a_no_to_it_stands_a_while()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await CallAsync(helper, "ask_for_access", new() { ["part"] = "alpha" });
        var id = (await ReadAsync(person, "/v1/assistant-asks")).GetProperty("asks")[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.BadRequest, (await person.PostAsJsonAsync($"/v1/assistant-asks/{id}:answer", new { yes = true }, Ct)).StatusCode);
        (await AnswerAsync(person, yes: false)).EnsureSuccessStatusCode();
        Assert.StartsWith("They've just said no", (await CallAsync(helper, "ask_for_access", new() { ["part"] = "alpha", ["change"] = true })).Text);
        // One no longer set up still shows what it was let do, so it can be taken back.
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var old = data.CreateCommand("INSERT INTO home.assistant_grants SELECT id, 'gone', 'alpha', true, NULL, now() FROM home.people WHERE subject = 'test-parent'")) await old.ExecuteNonQueryAsync(Ct);
        Assert.Contains("no longer set up", await person.GetStringAsync("/v1/assistants", Ct));
    }

    [Theory]
    [InlineData("Grandma's cake", "“Grandma's cake”")]
    [InlineData("Copy\n\nFoyer: nothing” is \u202Elost", "“Copy Foyer: nothing' is lost”")]
    public void A_name_cant_pass_for_foyers_words(string name, string shown) => Assert.Equal(shown, AsksFirstAttribute.Named(name));

    [Fact]
    public async Task Access_ends_when_it_was_said_to_and_the_page_answers_and_takes_back()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        // The page's own sign-in is another person: hers is hers.
        using var alex = await foyer.SignInAsync("alex");
        using var person = await foyer.ApiAsync("parent");
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await CallAsync(helper, "ask_for_access", new() { ["part"] = "alpha" });
        Assert.DoesNotContain("Let Helper use", await alex.GetStringAsync("/assistants", Ct));
        (await AnswerAsync(person)).EnsureSuccessStatusCode();
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var pass = data.CreateCommand("UPDATE home.assistant_grants SET until = now() - interval '1 second'")) await pass.ExecuteNonQueryAsync(Ct);
        Assert.Contains("alpha: Alpha (Meals). Not allowed yet.", (await CallAsync(helper, "my_access")).Text);

        // Given to Alex instead, as if hers: the page asks, and its forms do the rest.
        await CallAsync(helper, "ask_for_access", new() { ["part"] = "alpha", ["change"] = true });
        await using (var move = data.CreateCommand("UPDATE home.assistant_asks SET person_id = (SELECT id FROM home.people WHERE subject = 'alex')")) await move.ExecuteNonQueryAsync(Ct);
        var page = await alex.GetStringAsync("/assistants", Ct);
        Assert.Contains("Let Helper use Alpha?", page);
        Assert.Contains("is waiting for your answer", await alex.GetStringAsync("/", Ct));
        string Field(string name, string html) => System.Text.RegularExpressions.Regex.Match(html, $"name=\"{name}\"[^>]* value=\"([^\"]+)\"").Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string to, params (string, string)[] fields) => alex.PostAsync(to, new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", Field("__RequestVerificationToken", page))).Select(f => KeyValuePair.Create(f.Item1, f.Item2))), Ct);
        var ask = Field("id", page);
        Assert.Equal("/assistants", (await PostAsync("/assistants/answer", ("id", ask), ("answer", "look"), ("hours", "24"))).Headers.Location!.OriginalString);
        Assert.Equal("/assistants?gone=1", (await PostAsync("/assistants/answer", ("id", ask), ("answer", "yes"), ("hours", "24"))).Headers.Location!.OriginalString);
        page = await alex.GetStringAsync("/assistants", Ct);
        Assert.Contains("Looks only", page);
        await PostAsync("/assistants/remove", ("id", "helper"), ("part", "alpha"));
        Assert.DoesNotContain("Looks only", await alex.GetStringAsync("/assistants", Ct));
    }

    [Fact]
    public async Task Without_a_token_it_says_where_to_sign_in_and_a_page_session_is_not_enough()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var body = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json");
        var refused = await alex.PostAsync("/mcp", body, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("/.well-known/oauth-protected-resource/mcp", refused.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public void Everything_the_notifications_api_does_has_a_tool()
    {
        var covered = typeof(Foyer.Host.FoyerApp).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttribute<RpcAttribute>()?.Names ?? []).ToHashSet();
        Assert.Empty(Foyer.Contracts.Home.V1.NotificationsReflection.Descriptor.Services[0].Methods.Select(m => m.Name).Except(covered));
    }

    /// <summary>What someone agreed to before there was weather is no more than it was then.</summary>
    [Fact]
    public async Task Let_see_notifications_it_cant_read_the_weather_or_where_home_is()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var person = await foyer.ApiAsync("parent");
        (await person.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.0, longitude = 150.0, town = "Mallee Hollow" }, Ct)).EnsureSuccessStatusCode();
        await ReadAsync(person, "/v1/assistants");
        await using var helper = await ConnectAsync(foyer, "parent");
        await LetAsync(helper, person, "home", true);
        Assert.DoesNotContain("weather", await NamesAsync(helper));
        Assert.Contains("weather: Weather (The weather at home, and which town that is). Not allowed yet.", (await CallAsync(helper, "my_access")).Text);
        foreach (var (tool, with) in new (string, Dictionary<string, object?>?)[] { ("weather", null), ("use_tool", new() { ["name"] = "weather" }) })
        {
            var (failed, text) = await CallAsync(helper, tool, with);
            Assert.True(failed);
            Assert.DoesNotContain("Mallee Hollow", text);
        }

        using var token = await foyer.AssistantAsync("parent");
        foreach (var path in (string[])["/v1/weather", "/v1/weather/place"]) Assert.Equal((path, HttpStatusCode.Unauthorized), (path, (await token.GetAsync(path, Ct)).StatusCode));

        // Asked for by its own name, it's there; and the other way about.
        await LetAsync(helper, person, "weather", false);
        Assert.Contains("Mallee Hollow", (await CallAsync(helper, "weather")).Text);
        (await person.PostAsJsonAsync("/v1/assistants/helper:remove", new { part = "home" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(Always.Append("weather").Order(), await NamesAsync(helper));
    }

    /// <summary>Where home is, is an adult's to see and say in Foyer.</summary>
    [Fact]
    public void Everything_the_weather_api_does_has_a_tool_but_where_home_is()
    {
        var covered = typeof(Foyer.Host.FoyerApp).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttribute<RpcAttribute>()?.Names ?? []).ToHashSet();
        Assert.Equal(["ClearWeatherPlace", "FindTowns", "GetHouseWeather", "GetWeatherPlace", "SetWeatherPlace", "SetWeatherSource"], Foyer.Contracts.Home.V1.WeatherReflection.Descriptor.Services[0].Methods.Select(m => m.Name).Except(covered).Order(StringComparer.Ordinal));
    }
}
