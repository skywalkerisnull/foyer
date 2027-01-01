using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Home;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>What a review of the services given on pages found, each held here.</summary>
public sealed class ServiceReviewTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RunBy = "--Foyer:RunBy=alex,test-parent";
    private const string Slow = "--Home:SettingsLook=00:00:10";
    private const string Api = "/v1/running/services/gateway";
    private const string At = "http://gateway.example:4000", Elsewhere = "http://other.example:4000", Near = "Nobody Pty Ltd";
    private static readonly string[] Files = [RunBy, .. Arrangement.WithLumen];

    private async Task<Arrangement> StartAsync(string database, params string[] extra)
    {
        var foyer = await Arrangement.StartOnAsync(database, services, false, ["alpha"], () => [new Alpha()], null, extra);
        foyer.Gateway.Aliases = ["mock"];
        foyer.Gateway.Does = (_, _) => new("""{"best":"peas","count":1}""");
        return foyer;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient api, string address, string key) =>
        api.PutAsJsonAsync(Api, new { values = new { address, key }, models = new[] { new { alias = "mock", title = "", sentTo = Near } } }, Ct);

    private static async Task SaveAsync(HttpClient api, string address, string key) => (await PutAsync(api, address, key)).EnsureSuccessStatusCode();

    private static Task<HttpResponseMessage> AgreeAsync(HttpClient api) => api.PostAsJsonAsync("/v1/model-parts/alpha:agree", new { sentTo = Near, agreed = true, uses = new[] { "alpha.tidy" } }, Ct);

    private static async Task<JsonElement> ModelsAsync(HttpClient api) => await api.GetFromJsonAsync<JsonElement>("/v1/models", Ct);

    private static async Task<bool> AgreedAsync(HttpClient api) =>
        (await ModelsAsync(api)).GetProperty("parts").EnumerateArray().Single(p => p.GetProperty("id").GetString() == "alpha").GetRawText().Contains("\"agreed\":true", StringComparison.Ordinal);

    private static async Task<string> FlatAsync(HttpClient api, string address) => (await api.GetStringAsync(address, Ct)).Replace(" ", "", StringComparison.Ordinal);

    private static async Task RunAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Of_an_address_in_the_servers_files_only_where_it_leads_is_shown()
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy, "--Lumen:LiteLlm:BaseUrl=http://somebody:word-one@gateway.example:4000/word-two?token=word-three", "--Lumen:SentTo=" + Near, "--Lumen:LiteLlm:DefaultModel=mock");
        using var api = await foyer.ApiAsync("parent");
        var alex = await foyer.SignInAsync("alex");
        foreach (var said in new[] { await api.GetStringAsync(Api, Ct), await api.GetStringAsync("/v1/running/services", Ct), await alex.GetStringAsync("/running/services/gateway", Ct) })
        {
            Assert.DoesNotContain("word-", said);
        }

        Assert.Contains(At, await api.GetStringAsync(Api, Ct));
    }

    [Fact]
    public async Task What_was_typed_as_an_address_is_never_put_in_an_address()
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy);
        var alex = await foyer.SignInAsync("alex");
        var token = Regex.Match(await alex.GetStringAsync("/connections", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var answer = await alex.PostAsync("/running/services/gateway", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["address"] = "http://somebody:word-one@gateway.example", ["key"] = "", ["alias"] = "mock", ["sent"] = Near,
        }), Ct);
        var there = Uri.UnescapeDataString(answer.Headers.Location!.OriginalString);
        Assert.Contains("error=", there);
        Assert.DoesNotContain("word-", there);
        Assert.DoesNotContain("gateway.example", there);
    }

    [Fact]
    public async Task A_change_that_couldnt_be_read_is_read_again()
    {
        var database = await services.NewDatabaseAsync();
        await using var one = await StartAsync(database, RunBy, Slow);
        await using var other = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + one.Keys);
        using var api = await other.ApiAsync("parent");
        await SaveAsync(api, At, MockGateway.Key);
        var (household, configuration) = (one.Front.Services.GetRequiredService<HouseholdSettings>(), one.Front.Services.GetRequiredService<IConfiguration>());
        await RunAsync(database, "ALTER TABLE home.connections RENAME TO connections_away");
        await Assert.ThrowsAnyAsync<Exception>(() => household.TakeUpAsync(Ct));
        await RunAsync(database, "ALTER TABLE home.connections_away RENAME TO connections");
        await household.TakeUpAsync(Ct);
        Assert.Equal(At, configuration["Lumen:LiteLlm:BaseUrl"]);
    }

    [Fact]
    public async Task Keeping_the_files_here_never_turns_on_what_they_turn_off()
    {
        var database = await services.NewDatabaseAsync();
        string carried = Directory.CreateTempSubdirectory("carried-").FullName;
        await using (var first = await StartAsync(database, [.. Files, "--Lumen:On=false", "--DataProtection:KeysPath=" + carried]))
        {
            using var api = await first.ApiAsync("parent");
            Assert.False((await ModelsAsync(api)).GetProperty("on").GetBoolean());
            (await api.PostAsJsonAsync(Api + ":keep", new { }, Ct)).EnsureSuccessStatusCode();
        }

        await using var second = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + carried);
        using var after = await second.ApiAsync("parent");
        Assert.False((await ModelsAsync(after)).GetProperty("on").GetBoolean());
        Directory.Delete(carried, true);
    }

    [Fact]
    public async Task A_gateway_changed_in_the_files_asks_to_be_agreed_to_again()
    {
        var database = await services.NewDatabaseAsync();
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        string[] keys = ["--DataProtection:KeysPath=" + carried];
        string[] moved = [.. Files, "--Lumen:LiteLlm:BaseUrl=" + Elsewhere, .. keys];
        await using (var first = await StartAsync(database, [.. Files, .. keys]))
        {
            using var api = await first.ApiAsync("parent");
            (await AgreeAsync(api)).EnsureSuccessStatusCode();
        }

        // A first start that has no note yet of which gateway the yeses were for keeps them.
        await RunAsync(database, "DELETE FROM home.settings WHERE id = 'home.gateway_for'");
        await using (var same = await StartAsync(database, [.. Files, .. keys]))
        {
            using var api = await same.ApiAsync("parent");
            Assert.True(await AgreedAsync(api));
            (await api.PostAsJsonAsync(Api + ":keep", new { }, Ct)).EnsureSuccessStatusCode();
            Assert.Contains("\"differsFromFiles\":false", await FlatAsync(api, Api));
        }

        await using (var there = await StartAsync(database, moved))
        {
            using var api = await there.ApiAsync("parent");
            Assert.False(await AgreedAsync(api));
            Assert.Contains("\"differsFromFiles\":true", await FlatAsync(api, Api));
            (await AgreeAsync(api)).EnsureSuccessStatusCode();
        }

        // The lines gone, the older copy is used: another gateway again.
        await using var copy = await StartAsync(database, [RunBy, .. keys]);
        using var after = await copy.ApiAsync("parent");
        Assert.False(await AgreedAsync(after));
        Directory.Delete(carried, true);
    }

    [Fact]
    public async Task Another_address_on_the_same_server_asks_for_the_key_and_the_yeses_again()
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy);
        using var api = await foyer.ApiAsync("parent");
        await SaveAsync(api, At + "/one", MockGateway.Key);
        (await api.PutAsJsonAsync("/v1/models/choices/home", new { model = "mock" }, Ct)).EnsureSuccessStatusCode();
        (await AgreeAsync(api)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(api, At + "/two", "")).StatusCode);
        await SaveAsync(api, At + "/two", MockGateway.Key);
        Assert.False(await AgreedAsync(api));
    }

    [Theory]
    [InlineData("http://localhost:4000")]
    [InlineData("http://postgres:4000")]
    public async Task The_files_address_a_page_couldnt_give_isnt_kept(string address)
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy, "--Lumen:LiteLlm:BaseUrl=" + address, "--Lumen:SentTo=" + Near, "--Lumen:LiteLlm:DefaultModel=mock");
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsJsonAsync(Api + ":keep", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_yes_isnt_taken_for_a_gateway_that_has_changed_meanwhile()
    {
        var database = await services.NewDatabaseAsync();
        await using var one = await StartAsync(database, RunBy, Slow);
        await using var other = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + one.Keys);
        using var here = await one.ApiAsync("parent");
        using var there = await other.ApiAsync("parent");
        await SaveAsync(here, At, MockGateway.Key);
        (await here.PutAsJsonAsync("/v1/models/choices/home", new { model = "mock" }, Ct)).EnsureSuccessStatusCode();
        await SaveAsync(there, Elsewhere, MockGateway.Key);
        Assert.Equal(HttpStatusCode.BadRequest, (await AgreeAsync(here)).StatusCode);
    }
}
