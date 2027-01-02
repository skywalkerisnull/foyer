using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Lumen;
using Foyer.Host.Models;
using Foyer.Host.Remembering;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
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

    private Task<Arrangement> StartAsync(string database, params string[] extra) => StartAsync(database, null, extra);

    /// <summary>One that hears of what another changed only when a test has it look. Neither of these can look first, however slow the machine is: the watch for settings, and the work that's due, some of which looks too.</summary>
    private async Task<Arrangement> StartUntoldAsync(string database)
    {
        var foyer = await StartAsync(database, s =>
        {
            foreach (var own in s.Where(d => d.ImplementationType == typeof(SettingsWatch) || d.ImplementationType == typeof(Foyer.Host.Due.DueLoop)).ToList()) s.Remove(own);
        }, RunBy, Slow);
        // Nor does another container tell it.
        await foyer.Front.Services.GetRequiredService<MemorySignal>().StopAsync(Ct);
        return foyer;
    }

    private async Task<Arrangement> StartAsync(string database, Action<IServiceCollection>? also, params string[] extra)
    {
        var foyer = await Arrangement.StartOnAsync(database, services, false, ["alpha"], () => [new Alpha()], also, extra);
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
        await using var one = await StartUntoldAsync(database);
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
            // Where an older version looks, too, or it'd be taken back at the next start.
            await using var scope = first.Front.Services.CreateAsyncScope();
            var old = scope.ServiceProvider.GetRequiredService<HomeDbContext>().Set<SettingEntity>();
            Assert.Equal("false", await old.Where(s => s.Id == "home.lumen").Select(s => s.Value).SingleOrDefaultAsync(Ct));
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
        await using var one = await StartUntoldAsync(database);
        await using var other = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + one.Keys);
        using var here = await one.ApiAsync("parent");
        using var there = await other.ApiAsync("parent");
        await SaveAsync(here, At, MockGateway.Key);
        (await here.PutAsJsonAsync("/v1/models/choices/home", new { model = "mock" }, Ct)).EnsureSuccessStatusCode();
        await SaveAsync(there, Elsewhere, MockGateway.Key);
        Assert.Equal(HttpStatusCode.BadRequest, (await AgreeAsync(here)).StatusCode);
    }

    /// <summary>What the server notes for itself about a service is never a caller's to give.</summary>
    [Theory]
    [InlineData("gateway", "source")]
    [InlineData("gateway", "off")]
    [InlineData("gateway", "usual")]
    [InlineData("gateway", "made_up_field")]
    [InlineData("google", "source")]
    [InlineData("google", "off")]
    [InlineData("google", "made_up_field")]
    public async Task Only_a_services_own_fields_can_be_given(string service, string field)
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy);
        using var api = await foyer.ApiAsync("parent");
        var values = service == "gateway" ? new Dictionary<string, string> { ["address"] = At, ["key"] = MockGateway.Key }
            : new Dictionary<string, string> { ["client_id"] = "made-up.apps.googleusercontent.com", ["client_secret"] = "made-up-word" };
        values[field] = "mock";
        var models = service == "gateway" ? new[] { new { alias = "mock", title = "", sentTo = Near } } : [];
        var answer = await api.PutAsJsonAsync("/v1/running/services/" + service, new { values, models }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains(field, await answer.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain("\"kept\":true", await FlatAsync(api, "/v1/running/services/" + service));
    }

    [Fact]
    public async Task Only_the_gateway_has_models()
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy);
        using var api = await foyer.ApiAsync("parent");
        var answer = await api.PutAsJsonAsync("/v1/running/services/google",
            new { values = new { client_id = "made-up.apps.googleusercontent.com", client_secret = "made-up-word" }, models = new[] { new { alias = "mock", title = "", sentTo = Near } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains("models", await answer.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A trace collector or a file store may share a machine with the gateway: only what they listen on is theirs.</summary>
    [Fact]
    public async Task A_gateway_may_share_a_machine_with_what_Foyer_uses_outside_its_own_containers()
    {
        await using var foyer = await StartAsync(await services.NewDatabaseAsync(), RunBy, "--OTEL_EXPORTER_OTLP_ENDPOINT=http://192.0.2.7:4317");
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(api, "http://192.0.2.7:4317", MockGateway.Key)).StatusCode);
        await SaveAsync(api, "http://192.0.2.7:4000", MockGateway.Key);
    }

    [Fact]
    public async Task A_yes_doesnt_outlast_a_start_without_its_gateway()
    {
        var database = await services.NewDatabaseAsync();
        await using (var first = await StartAsync(database, Files))
        {
            using var api = await first.ApiAsync("parent");
            (await AgreeAsync(api)).EnsureSuccessStatusCode();
        }

        // A first start after an update has no note of which gateway the yes was for.
        await RunAsync(database, "DELETE FROM home.settings WHERE id = 'home.gateway_for'");
        await using (var without = await StartAsync(database, RunBy))
        {
        }

        await using var other = await StartAsync(database, [.. Files, "--Lumen:LiteLlm:BaseUrl=" + Elsewhere]);
        using var after = await other.ApiAsync("parent");
        Assert.False(await AgreedAsync(after));
    }

    [Fact]
    public async Task Keeping_the_files_here_leaves_what_the_home_has_said_of_AI()
    {
        var database = await services.NewDatabaseAsync();
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        string[] keys = ["--DataProtection:KeysPath=" + carried];
        await using (var first = await StartAsync(database, [.. Files, .. keys]))
        {
            await first.Front.Services.GetRequiredService<HouseholdSettings>().KeepOnAsync(LumenSettings.On, Ct);
        }

        await using (var off = await StartAsync(database, [.. Files, "--Lumen:On=false", .. keys]))
        {
            using var api = await off.ApiAsync("parent");
            (await api.PostAsJsonAsync(Api + ":keep", new { }, Ct)).EnsureSuccessStatusCode();
        }

        await using var second = await StartAsync(database, [RunBy, .. keys]);
        using var after = await second.ApiAsync("parent");
        Assert.True((await ModelsAsync(after)).GetProperty("on").GetBoolean());
        Directory.Delete(carried, true);
    }

    [Fact]
    public async Task The_note_of_which_gateway_is_no_setting()
    {
        var database = await services.NewDatabaseAsync();
        await using (var first = await StartAsync(database, Files))
        {
        }

        await using var second = await StartAsync(database, Files);
        await second.Front.Services.GetRequiredService<HouseholdSettings>().TakeUpAsync(Ct);
        await using var scope = second.Front.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        Assert.True(await db.Set<SettingEntity>().AnyAsync(s => s.Id == "home.gateway_for", Ct));
        Assert.False(await db.Set<SettingValueEntity>().AnyAsync(s => s.Setting == "home.gateway_for", Ct));
        Assert.False(await db.Set<SettingChangeEntity>().AnyAsync(s => s.Setting == "home.gateway_for", Ct));
    }

    [Fact]
    public async Task A_read_that_fails_takes_up_neither_the_choices_nor_the_services()
    {
        var database = await services.NewDatabaseAsync();
        await using var one = await StartUntoldAsync(database);
        await using var other = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + one.Keys);
        using var api = await other.ApiAsync("parent");
        await SaveAsync(api, At, MockGateway.Key);
        (await api.PutAsJsonAsync("/v1/models/choices/home", new { model = "mock" }, Ct)).EnsureSuccessStatusCode();
        var (household, choices) = (one.Front.Services.GetRequiredService<HouseholdSettings>(), one.Front.Services.GetRequiredService<ModelChoices>());
        await household.TakeUpAsync(Ct);
        Assert.Equal("mock", choices.ChosenFor(ModelChoices.Home));
        await SaveAsync(api, Elsewhere, MockGateway.Key);
        (await api.PutAsJsonAsync(Api, new { values = new { address = Elsewhere, key = "" }, models = new[] { new { alias = "mock", title = "", sentTo = "Somebody else" } } }, Ct)).EnsureSuccessStatusCode();
        await RunAsync(database, "ALTER TABLE home.connections RENAME TO connections_away");
        await Assert.ThrowsAnyAsync<Exception>(() => household.TakeUpAsync(Ct));
        Assert.Equal("mock", choices.ChosenFor(ModelChoices.Home));
        await RunAsync(database, "ALTER TABLE home.connections_away RENAME TO connections");
        await household.TakeUpAsync(Ct);
        Assert.Null(choices.ChosenFor(ModelChoices.Home));
    }

    [Fact]
    public async Task When_another_gateway_comes_into_use_the_old_yeses_are_already_gone()
    {
        var database = await services.NewDatabaseAsync();
        await using var one = await StartUntoldAsync(database);
        await using var other = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + one.Keys);
        using var api = await other.ApiAsync("parent");
        await SaveAsync(api, At, MockGateway.Key);
        (await api.PutAsJsonAsync("/v1/models/choices/home", new { model = "mock" }, Ct)).EnsureSuccessStatusCode();
        (await AgreeAsync(api)).EnsureSuccessStatusCode();
        var (household, choices, configuration) = (one.Front.Services.GetRequiredService<HouseholdSettings>(), one.Front.Services.GetRequiredService<ModelChoices>(), one.Front.Services.GetRequiredService<IConfiguration>());
        await household.TakeUpAsync(Ct);
        Assert.Single(choices.AgreedFor("alpha"));

        // Looked at the moment the address changes, before anything else is done.
        var between = new List<int>();
        using var watching = ChangeToken.OnChange(configuration.GetReloadToken, () =>
        {
            if (configuration["Lumen:LiteLlm:BaseUrl"] == Elsewhere) between.Add(choices.AgreedFor("alpha").Count);
        });
        await SaveAsync(api, Elsewhere, MockGateway.Key);
        await household.TakeUpAsync(Ct);
        Assert.NotEmpty(between);
        Assert.Equal(0, between[0]);
    }

    /// <summary>A lock is whoever runs Foyer's, not the home's own word, so copying doesn't make it that.</summary>
    [Fact]
    public async Task Keeping_the_files_here_doesnt_make_a_lock_the_homes_own_word()
    {
        var database = await services.NewDatabaseAsync();
        await using (var first = await StartAsync(database, RunBy))
        {
            await using var scope = first.Front.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            db.Add(new SettingValueEntity { Setting = LumenSettings.On.Id, Level = (short)From.Platform, Subject = "", Value = "true", Locked = true, Version = 1 });
            await db.SaveChangesAsync(Ct);
        }

        await using var off = await StartAsync(database, [.. Files, "--Lumen:On=false"]);
        using var api = await off.ApiAsync("parent");
        (await api.PostAsJsonAsync(Api + ":keep", new { }, Ct)).EnsureSuccessStatusCode();
        await using var after = off.Front.Services.CreateAsyncScope();
        var old = after.ServiceProvider.GetRequiredService<HomeDbContext>().Set<SettingEntity>();
        Assert.Equal("false", await old.Where(s => s.Id == LumenSettings.On.Id).Select(s => s.Value).SingleOrDefaultAsync(Ct));
    }

    /// <summary>The gateway changes in the moment between the yes being checked and the question being sent: it goes where the yes was for.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_question_goes_to_the_gateway_its_yes_was_checked_for(bool chat)
    {
        var database = await services.NewDatabaseAsync();
        await using var one = await StartUntoldAsync(database);
        await using var other = await StartAsync(database, RunBy, "--DataProtection:KeysPath=" + one.Keys);
        using var there = await other.ApiAsync("parent");
        await SaveAsync(there, At, MockGateway.Key);
        (await there.PutAsJsonAsync("/v1/models/choices/home", new { model = "mock" }, Ct)).EnsureSuccessStatusCode();
        (await AgreeAsync(there)).EnsureSuccessStatusCode();
        var (household, gateway) = (one.Front.Services.GetRequiredService<HouseholdSettings>(), one.Front.Services.GetRequiredService<Gateway>());
        await household.TakeUpAsync(Ct);
        using var api = await one.ApiAsync("parent");

        // Saved and taken up inside the hook, so that nothing else can take it up first however slow the machine is.
        var changed = 0;
        gateway.Checked = async () =>
        {
            if (Interlocked.Exchange(ref changed, 1) != 0) return;
            await SaveAsync(there, Elsewhere, "another-made-up-word");
            await household.TakeUpAsync(Ct);
        };
        if (chat)
        {
            (await api.PostAsJsonAsync("/v1/lumen/questions", new { text = "Hello", part = "alpha" }, Ct)).EnsureSuccessStatusCode();
            for (var i = 0; i < 200 && one.Gateway.Asked.IsEmpty; i++) await Task.Delay(50, Ct);
        }
        else await api.GetStringAsync("/alpha/v1/tidied", Ct);

        Assert.Equal(1, changed);
        // The stand-in is at the first address alone, and turns away any other.
        Assert.NotEmpty(one.Gateway.Asked);
        Assert.Equal(MockGateway.Key, one.Gateway.Keys.First());
    }
}
