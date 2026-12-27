using System.Net;
using System.Text;
using Foyer.Tests;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Data;

namespace Prospera.IntegrationTests;

/// <summary>Prospera beside Foyer in one server, and in a server of its own behind it: the same either way, and only for adults.</summary>
[Collection(ArrangementCollection.Name)]
public class ArrangementTests(Services services)
{
    private const string Name = "ZQGROCERIES";

    private const string Waiting = "1 transaction has no category";

    /// <summary>What is searched for: a page repeats that, but not the rest of the name.</summary>
    private const string Part = "ZQGROC";

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static readonly string[] Reads =
    [
        "/prospera", "/prospera/overview", "/prospera/week", "/prospera/accounts", "/prospera/people", "/prospera/people/add", "/prospera/choose", "/prospera/search", "/prospera/attention",
        "/prospera/attention/count", "/prospera/export/everything", "/prospera/export/transactions", "/prospera/whole?page=/prospera/week",
        "/prospera/_parts/card", "/prospera/_parts/attention", "/prospera/_parts/search?q=" + Part,
    ];

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()]);

    /// <summary>An adult with something to find and something that needs a look.</summary>
    private static async Task<HttpClient> SetUpAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        var alex = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
        var sam = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = Name });
        using var home = new Household { Client = api, Alex = alex, Sam = sam };
        await home.SpendAsync(await home.AddAsync(), Household.Day(2026, 12, 1), -12_00);
        return await foyer.SignInAsync("alex");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_adult_has_its_pages_api_card_search_and_files(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var adult = await SetUpAsync(foyer);

        using var unlinked = await adult.GetAsync("/prospera/week?view=month", Ct);
        Assert.Equal("/prospera/choose?return=%2Fprospera%2Fweek%3Fview%3Dmonth", unlinked.Headers.Location?.OriginalString);
        var choose = await adult.ReadPageAsync("/prospera/choose");
        using var chosen = await adult.SendAsync(Pages.FormRequest(choose, "/prospera/choose/link", ("person_id", "new"), ("new_display_name", "Robin")), Ct);
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);

        foreach (var page in (string[])["/prospera/overview", "/prospera/week", "/prospera/people"]) await adult.ReadPageAsync(page);
        Assert.Contains(Name, await adult.ReadPageAsync("/prospera/people"), StringComparison.Ordinal);
        var home = await adult.GetStringAsync("/", Ct);
        Assert.Contains("<h2>Money</h2>", home, StringComparison.Ordinal);
        Assert.Contains(Waiting, home, StringComparison.Ordinal);
        Assert.Contains(Name, await adult.GetStringAsync("/search?q=" + Part, Ct), StringComparison.Ordinal);
        foreach (var file in (string[])[.. new ProsperaModule().Info.Stylesheets!, .. new ProsperaModule().Info.Scripts!])
        {
            using var answer = await adult.GetAsync(file, Ct);
            Assert.True(answer.IsSuccessStatusCode, file);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_child_gets_nothing_from_any_of_it(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var adult = await SetUpAsync(foyer);
        using var child = await foyer.SignInAsync("child-robin");
        using var api = await foyer.ApiAsync("child");

        await RefusedAsync(child, api, "closed", HttpStatusCode.NotFound);
        await NotMentionedAsync(child);

        // Even when Settings opens it to everyone.
        await using (var db = NpgsqlDataSource.Create(foyer.Database))
        {
            await using var open = db.CreateCommand("UPDATE home.parts SET adults_only = false WHERE id = 'prospera'");
            Assert.Equal(1, await open.ExecuteNonQueryAsync(Ct));
        }

        await Arrangement.SettleAsync();
        await RefusedAsync(child, api, "opened", null);
        Assert.DoesNotContain(Name, await child.GetStringAsync("/search?q=" + Part, Ct), StringComparison.Ordinal);
        var home = await child.GetStringAsync("/", Ct);
        Assert.DoesNotContain("<h2>Money</h2>", home, StringComparison.Ordinal);
        Assert.DoesNotContain(Waiting, home, StringComparison.Ordinal);
    }

    /// <param name="status">What each is answered; null for anything that isn't an answer.</param>
    private static async Task RefusedAsync(HttpClient child, HttpClient api, string when, HttpStatusCode? status)
    {
        var got = new List<string>();
        foreach (var address in Reads)
        {
            using var answer = await child.GetAsync(address, Ct);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            var isNothing = status is { } expected ? answer.StatusCode == expected : !answer.IsSuccessStatusCode || (address.Contains("/_parts/", StringComparison.Ordinal) && text is "[]" or "");
            if (!isNothing || text.Contains(Name, StringComparison.Ordinal)) got.Add($"{when}: {address} {(int)answer.StatusCode}");
        }

        foreach (var address in (string[])["/prospera/people/add", "/prospera/accounts/add", "/prospera/search/show", "/prospera/search/results", "/prospera/import/upload"])
        {
            using var answer = await child.PostAsync(address, new FormUrlEncodedContent([new("display_name", "x")]), Ct);
            if (answer.IsSuccessStatusCode) got.Add($"{when}: POST {address} {(int)answer.StatusCode}");
        }

        foreach (var address in (string[])["/prospera/v1/me", "/prospera/v1/people", "/prospera/v1/accounts", "/prospera/v1/net-worth"])
        {
            using var answer = await api.GetAsync(address, Ct);
            if (answer.StatusCode != (status ?? HttpStatusCode.Forbidden)) got.Add($"{when}: {address} {(int)answer.StatusCode}");
        }

        Assert.Empty(got);
    }

    private static async Task NotMentionedAsync(HttpClient child)
    {
        foreach (var page in (string[])["/", "/search?q=" + Part]) Assert.DoesNotContain("/prospera/", (await child.GetStringAsync(page, Ct)).Replace("/prospera/_assets/", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>Foyer has no way in for AI assistants yet, whatever its settings say.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task There_is_no_mcp_server(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()],
            "--Auth:AssistantAudience=prospera-assistant-api", "--Auth:AssistantScope=assistant_read", "--Auth:AssistantClientId=prospera-assistant", "--Auth:MockSignIn=true", "--Auth:InventedData=true");
        using var api = await foyer.ApiAsync("parent");
        using var asked = await api.SendAsync(new(HttpMethod.Post, "/prospera/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
            Headers = { Accept = { new("application/json"), new("text/event-stream") } },
        }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, asked.StatusCode);
        Assert.False((await api.CallAsync<AssistantAccess>(HttpMethod.Get, "/prospera/v1/assistant")).Available);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Its_tables_and_triggers_are_in_its_own_schema_and_the_extension_in_public(bool split)
    {
        await using var foyer = await StartAsync(split);
        await using var db = NpgsqlDataSource.Create(foyer.Database);

        Assert.Equal(["public"], await ReadAsync(db, "SELECT n.nspname::text FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'btree_gist'"));
        Assert.Empty(await ReadAsync(db, "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Equal(["prospera"], await ReadAsync(db, "SELECT DISTINCT n.nspname::text FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE t.tgname LIKE 'household_moved%'"));
        var unwatched = await ReadAsync(db, """
            SELECT c.relname::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'prospera' AND c.relkind = 'r' AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid = c.oid AND t.tgname = 'household_moved') ORDER BY 1
            """);
        Assert.Equal(["__EFMigrationsHistory", .. HouseholdVersion.LeftOut, "household_version"], unwatched.Order(StringComparer.Ordinal));
        Assert.Equal(["1"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.budgets"));
        Assert.NotEqual(["0"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.categories"));
    }

    private static async Task<List<string>> ReadAsync(NpgsqlDataSource db, string sql)
    {
        await using var command = db.CreateCommand(sql);
        await using var rows = await command.ExecuteReaderAsync(Ct);
        var all = new List<string>();
        while (await rows.ReadAsync(Ct)) all.Add(rows.GetString(0));
        return all;
    }
}

[CollectionDefinition(Name)]
public sealed class ArrangementCollection : ICollectionFixture<Services>
{
    public const string Name = "prospera in foyer";
}
