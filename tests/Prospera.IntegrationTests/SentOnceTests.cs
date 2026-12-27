using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Server;

namespace Prospera.IntegrationTests;

/// <summary>A form that is sent twice, because its answer was lost or its button was pressed twice, does its work once. Whole and split.</summary>
[Collection(ArrangementCollection.Name)]
public partial class SentOnceTests(Services services)
{
    private const string Add = "/prospera/people/add";

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    public static TheoryData<bool> Both => [false, true];

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults());

    /// <summary>A sign-in with a person of its own.</summary>
    private static async Task<HttpClient> SignInAsync(Arrangement foyer, string username)
    {
        var browser = await foyer.SignInAsync(username);
        using var chosen = await browser.SendFormAsync("/prospera/choose", "/prospera/choose/link", ("person_id", "new"), ("new_display_name", username));
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        return browser;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient browser, string form, string name, bool panel = false, string? change = null)
    {
        var request = Pages.FormRequest(form, Add, ("display_name", name));
        if (panel) request.Headers.Add("X-Prospera-Panel", "1");
        if (change is not null) request.Headers.Add("X-Foyer-Change", change);
        return browser.SendAsync(request, Ct);
    }

    private static async Task<long> CountAsync(Arrangement foyer, string name)
    {
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await using var count = db.CreateCommand("SELECT count(*) FROM prospera.people WHERE display_name = $1");
        count.Parameters.Add(new() { Value = name });
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    private static async Task RunAsync(Arrangement foyer, string sql)
    {
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await using var command = db.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [GeneratedRegex("""name="sent_once" value="([^"]+)""")]
    private static partial Regex SentOnce();

    [Theory, MemberData(nameof(Both))]
    public async Task Sent_twice_it_is_done_once_and_answered_as_the_first_was(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await SignInAsync(foyer, "alex");

        var form = await alex.ReadPageAsync(Add);
        for (var i = 0; i < 3; i++)
        {
            using var answer = await SendAsync(alex, form, "Robin");
            Assert.Equal((HttpStatusCode.Redirect, "/prospera/people"), (answer.StatusCode, answer.Headers.Location?.OriginalString));
        }

        Assert.Equal(1, await CountAsync(foyer, "Robin"));

        // In a panel, the first says what was done and the next that it was done already.
        form = await alex.ReadPageAsync(Add);
        for (var i = 0; i < 2; i++)
        {
            using var answer = await SendAsync(alex, form, "Kit", panel: true);
            Assert.Equal((HttpStatusCode.NoContent, "/prospera/people", i == 0 ? "Added%20Kit" : "This%20was%20saved%20already"),
                (answer.StatusCode, answer.Headers.GetValues("X-Prospera-Then").Single(), answer.Headers.GetValues("X-Prospera-Said").Single()));
        }

        Assert.Equal(1, await CountAsync(foyer, "Kit"));

        // The form opened again is another.
        using var again = await alex.SendFormAsync(Add, Add, ("display_name", "Kit"));
        Assert.Equal(2, await CountAsync(foyer, "Kit"));
    }

    /// <summary>Someone may have meant to add a second one just like it, so the page says that it wasn't added.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Without_scripts_the_page_says_once_that_it_was_saved_already(bool split)
    {
        const string Already = "This was saved already.";
        await using var foyer = await StartAsync(split);
        using var alex = await SignInAsync(foyer, "alex");
        var form = await alex.ReadPageAsync(Add);

        (await SendAsync(alex, form, "Robin")).Dispose();
        Assert.DoesNotContain(Already, await alex.ReadPageAsync("/prospera/people"));

        (await SendAsync(alex, form, "Robin")).Dispose();
        // One that is only fetched in case it is wanted neither says it nor uses it up.
        using var ahead = new HttpRequestMessage(HttpMethod.Get, "/prospera/people");
        ahead.Headers.Add("X-Prospera-Page", "1");
        using var fetched = await alex.SendAsync(ahead, Ct);
        Assert.DoesNotContain(Already, await fetched.ReadHtmlAsync());
        Assert.Contains(Already, await alex.ReadPageAsync("/prospera/people"));
        Assert.DoesNotContain(Already, await alex.ReadPageAsync("/prospera/people"));

        // Another is saved as ever.
        (await SendAsync(alex, form, "Kit")).Dispose();
        Assert.DoesNotContain(Already, await alex.ReadPageAsync("/prospera/people"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Sent_several_times_at_the_same_moment_it_is_done_once(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await SignInAsync(foyer, "alex");
        var form = await alex.ReadPageAsync(Add);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SendAsync(alex, form, "Robin")));

        Assert.All(answers, a => Assert.Equal((HttpStatusCode.Redirect, "/prospera/people"), (a.StatusCode, a.Headers.Location?.OriginalString)));
        foreach (var answer in answers) answer.Dispose();
        Assert.Equal(1, await CountAsync(foyer, "Robin"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Refused_it_can_be_sent_again_and_other_content_is_another(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await SignInAsync(foyer, "alex");
        var form = await alex.ReadPageAsync(Add);

        for (var i = 0; i < 2; i++)
        {
            using var refused = await SendAsync(alex, form, "");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }

        // Put right, then sent twice.
        for (var i = 0; i < 2; i++) (await SendAsync(alex, form, "Robin")).Dispose();
        Assert.Equal(1, await CountAsync(foyer, "Robin"));

        // Gone back to, to add another, whose answer is lost too.
        for (var i = 0; i < 2; i++) (await SendAsync(alex, form, "Kit")).Dispose();
        Assert.Equal((1, 1), (await CountAsync(foyer, "Robin"), await CountAsync(foyer, "Kit")));

        // One that is refused leaves what was done before it as it was.
        (await SendAsync(alex, form, "")).Dispose();
        (await SendAsync(alex, form, "Kit")).Dispose();
        Assert.Equal(1, await CountAsync(foyer, "Kit"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Another_persons_is_their_own_and_nothing_typed_is_kept(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await SignInAsync(foyer, "alex");
        using var sam = await SignInAsync(foyer, "sam");
        var (first, second) = (await alex.ReadPageAsync(Add), await sam.ReadPageAsync(Add));
        var id = SentOnce().Match(first).Groups[1].Value;
        Assert.NotEmpty(id);
        second = SentOnce().Replace(second, $"name=\"sent_once\" value=\"{id}");

        for (var i = 0; i < 2; i++)
        {
            (await SendAsync(alex, first, "ZQROBIN")).Dispose();
            (await SendAsync(sam, second, "ZQROBIN")).Dispose();
        }

        Assert.Equal(2, await CountAsync(foyer, "ZQROBIN"));
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await using var kept = db.CreateCommand("SELECT string_agg(s::text, '|') FROM prospera.sent_forms s");
        Assert.DoesNotContain("ZQROBIN", (string)(await kept.ExecuteScalarAsync(Ct))!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the server remembers outlasts it. If it stopped halfway nobody knows whether it was done, so the person is asked to look.</summary>
    [Fact]
    public async Task After_the_server_stopped_it_is_still_done_once()
    {
        await using var foyer = await StartAsync(split: true);
        using var alex = await SignInAsync(foyer, "alex");
        var form = await alex.ReadPageAsync(Add);
        (await SendAsync(alex, form, "Robin")).Dispose();

        await foyer.StopOneAsync("prospera");
        await foyer.StartOneAsync("prospera");
        await Arrangement.SettleAsync();
        using var again = await SendAsync(alex, form, "Robin");
        Assert.Equal((HttpStatusCode.Redirect, "/prospera/people"), (again.StatusCode, again.Headers.Location?.OriginalString));
        Assert.Equal(1, await CountAsync(foyer, "Robin"));

        await RunAsync(foyer, "UPDATE prospera.sent_forms SET is_done = false");
        using var unsure = await SendAsync(alex, form, "Robin");
        var page = await unsure.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.Conflict, unsure.StatusCode);
        Assert.Contains("may be saved already", page, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(foyer, "Robin"));

        // Looked for and not there: the same form, sent again, does it.
        (await SendAsync(alex, page, "Robin")).Dispose();
        Assert.Equal(2, await CountAsync(foyer, "Robin"));
    }

    /// <summary>Between the page and the API: what goes wrong with the next write to an address.</summary>
    private sealed class Trouble
    {
        public string? At { get; set; }
        /// <summary>The API does it, and its answer is lost. Otherwise it fails without doing it.</summary>
        public bool IsDone { get; set; }
    }

    private sealed class Troubled(Trouble trouble) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get || trouble.At is not { } at || !request.RequestUri!.AbsolutePath.EndsWith(at, StringComparison.Ordinal)) return await base.SendAsync(request, ct);
            trouble.At = null;
            if (!trouble.IsDone) return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("") };
            (await base.SendAsync(request, ct)).Dispose();
            throw new HttpRequestException("Lost.");
        }
    }

    [Fact]
    public async Task Failed_it_is_done_the_next_time_unless_some_of_it_may_have_been()
    {
        var trouble = new Trouble();
        await using var foyer = await Arrangement.StartAsync(services, false, ["prospera"], () => [new ProsperaModule()],
            s => s.OpenProsperaToAdults().AddHttpClient<Server.Web.ProsperaApiClient>().AddHttpMessageHandler(() => new Troubled(trouble)));
        using var alex = await SignInAsync(foyer, "alex");

        // It failed and wrote nothing.
        var form = await alex.ReadPageAsync(Add);
        trouble.At = "/v1/people";
        Assert.Equal([HttpStatusCode.InternalServerError, HttpStatusCode.Redirect], await TwiceAsync(() => SendAsync(alex, form, "Robin")));
        Assert.Equal(1, await CountAsync(foyer, "Robin"));

        // It was done, and the page never heard.
        form = await alex.ReadPageAsync(Add);
        (trouble.At, trouble.IsDone) = ("/v1/people", true);
        Assert.Equal([HttpStatusCode.InternalServerError, HttpStatusCode.Conflict], await TwiceAsync(() => SendAsync(alex, form, "Kit")));
        Assert.Equal(1, await CountAsync(foyer, "Kit"));

        // The account was added, and its balance wasn't.
        form = await alex.ReadPageAsync("/prospera/accounts/add");
        var owner = Regex.Match(form, "name=\"owners\" value=\"([^\"]+)").Groups[1].Value;
        (string, string)[] home = [("name", "House"), ("kind", "Property"), ("opening_date", "2026-01-01"), ("opening_balance_cents", "500000"), ("owners", owner)];
        (trouble.At, trouble.IsDone) = ("/values", false);
        Assert.Equal([HttpStatusCode.InternalServerError, HttpStatusCode.Conflict], await TwiceAsync(() => alex.SendAsync(Pages.FormRequest(form, "/prospera/accounts/add", home), Ct)));
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await using var count = db.CreateCommand("SELECT count(*) FROM prospera.accounts");
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));

        static async Task<HttpStatusCode[]> TwiceAsync(Func<Task<HttpResponseMessage>> send)
        {
            using var first = await send();
            using var second = await send();
            return [first.StatusCode, second.StatusCode];
        }
    }

    /// <summary>The shell's own way, for changes made offline, goes on as it was, and the two agree.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task One_with_the_shells_own_id_is_done_once_as_before(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await SignInAsync(foyer, "alex");
        var (form, change) = (await alex.ReadPageAsync(Add), Guid.NewGuid().ToString());

        using var first = await SendAsync(alex, form, "Robin", change: change);
        using var second = await SendAsync(alex, form, "Robin", change: change);
        using var third = await SendAsync(alex, form, "Robin");

        Assert.Equal([HttpStatusCode.Redirect, HttpStatusCode.NoContent, HttpStatusCode.Redirect], new[] { first, second, third }.Select(a => a.StatusCode));
        Assert.Equal(1, await CountAsync(foyer, "Robin"));
    }

    [Fact]
    public async Task What_is_old_is_forgotten_but_not_while_the_part_is_off()
    {
        await using var foyer = await StartAsync(split: false);
        using var alex = await SignInAsync(foyer, "alex");
        foreach (var name in (string[])["Robin", "Kit"]) (await alex.SendFormAsync(Add, Add, ("display_name", name))).Dispose();
        await RunAsync(foyer, "UPDATE prospera.sent_forms SET at = now() - interval '61 days' WHERE id = (SELECT min(id::text)::uuid FROM prospera.sent_forms)");

        await SetOnAsync(false);
        await Server.Web.SentFormCleaner.RoundAsync(foyer.Of("prospera").Services, Ct);
        Assert.Equal(2, await RowsAsync());

        await SetOnAsync(true);
        await Server.Web.SentFormCleaner.RoundAsync(foyer.Of("prospera").Services, Ct);
        Assert.Equal(1, await RowsAsync());

        async Task SetOnAsync(bool on)
        {
            using var api = await foyer.ApiAsync("parent");
            (await api.PutAsJsonAsync("/v1/parts/prospera", new { on }, Ct)).EnsureSuccessStatusCode();
            await Arrangement.SettleAsync();
        }

        async Task<long> RowsAsync()
        {
            await using var db = NpgsqlDataSource.Create(foyer.Database);
            await using var count = db.CreateCommand("SELECT count(*) FROM prospera.sent_forms");
            return (long)(await count.ExecuteScalarAsync(Ct))!;
        }
    }
}
