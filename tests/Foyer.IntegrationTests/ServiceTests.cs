using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foyer.IntegrationTests;

/// <summary>The services outside Foyer that whoever runs it gives on a page (ADR-0019): who may, that a secret only goes in, what a change asks to be agreed again, and the way across from the server's files.</summary>
public sealed class ServiceTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RunBy = "--Foyer:RunBy=alex,test-parent";
    private const string Api = "/v1/running/services/gateway";
    private const string At = "http://gateway.example:4000", Elsewhere = "http://other.example:4000";
    private const string Near = "Nobody Pty Ltd", Far = "Elsewhere Inc, abroad", Third = "A third Co, somewhere";

    public static TheoryData<bool> Both => new(false, true);

    private Task<Arrangement> StartAsync(bool split = false, Action<IServiceCollection>? also = null, params string[] extra) =>
        StartAsync(services, split, also, extra);

    private static async Task<Arrangement> StartAsync(Services services, bool split, Action<IServiceCollection>? also, string[] extra)
    {
        var foyer = await Arrangement.StartAsync(services, split, ["alpha", "gamma"], () => [new Alpha(), new Gamma()], also, [RunBy, .. extra]);
        foyer.Gateway.Aliases = ["mock", "far"];
        return foyer;
    }

    private static object Line(string alias, string sentTo) => new { alias, title = "", sentTo };

    private static Task<HttpResponseMessage> PutAsync(HttpClient api, string address, string key, params object[] models) =>
        api.PutAsJsonAsync(Api, new { values = new { address, key }, models }, Ct);

    private static async Task SaveAsync(HttpClient api, string address, string key, params object[] models)
    {
        var answer = await PutAsync(api, address, key, models);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
        await Arrangement.SettleAsync();
    }

    private static async Task AgreeAsync(HttpClient api, string part, string sentTo)
    {
        var parts = (await api.GetFromJsonAsync<JsonElement>("/v1/models", Ct)).GetProperty("parts").EnumerateArray();
        var uses = parts.Where(p => p.GetProperty("id").GetString() == part).SelectMany(p => p.GetProperty("uses").EnumerateArray()).Select(u => u.GetProperty("id").GetString()).ToList();
        (await api.PostAsJsonAsync($"/v1/model-parts/{part}:agree", new { sentTo, agreed = true, uses }, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task ChooseAsync(HttpClient api, string of, string model) => (await api.PutAsJsonAsync("/v1/models/choices/" + of, new { model }, Ct)).EnsureSuccessStatusCode();

    /// <summary>What Alpha's own code finds when it goes to ask, from wherever it runs.</summary>
    private static async Task<string> TidyAsync(HttpClient api)
    {
        await Arrangement.SettleAsync();
        return await api.GetStringAsync("/alpha/v1/tidied", Ct);
    }

    private static async Task<string> PostAsync(HttpClient browser, string to, params (string, string)[] fields)
    {
        var token = Regex.Match(await browser.GetStringAsync("/connections", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var answer = await browser.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
        return WebUtility.HtmlDecode(answer.Headers.Location is { } there ? await browser.GetStringAsync(there, Ct) : await answer.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Only_who_runs_Foyer_may_see_or_change_any_of_it()
    {
        await using var foyer = await StartAsync();
        var (alex, sam, child) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"), await foyer.SignInAsync("child-robin"));
        Assert.Contains("AI gateway", await alex.GetStringAsync("/running/services/gateway", Ct));
        foreach (var browser in new[] { sam, child, foyer.NewBrowser() })
        {
            using var page = await browser.GetAsync("/running/services/gateway", Ct);
            Assert.DoesNotContain("LiteLLM", await page.Content.ReadAsStringAsync(Ct));
            Assert.NotEqual(HttpStatusCode.OK, page.StatusCode);
        }

        foreach (var (api, refused) in new[] { (await foyer.ApiAsync("child"), HttpStatusCode.Forbidden), (await foyer.AssistantAsync("assistant"), HttpStatusCode.Unauthorized), (foyer.NewBrowser(), HttpStatusCode.Unauthorized) })
        {
            Assert.Equal(refused, (await api.GetAsync("/v1/running/services", Ct)).StatusCode);
            Assert.Equal(refused, (await PutAsync(api, At, "sk-made-up", Line("mock", Near))).StatusCode);
            Assert.Equal(refused, (await api.PostAsJsonAsync(Api + ":keep", new { }, Ct)).StatusCode);
            Assert.Equal(refused, (await api.PostAsJsonAsync(Api + ":try", new { }, Ct)).StatusCode);
            Assert.Equal(refused, (await api.DeleteAsync(Api, Ct)).StatusCode);
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_gateway_given_on_a_page_is_used_everywhere_and_its_key_only_goes_in(bool split)
    {
        var heard = new GoogleClientTests.Listener();
        await using var foyer = await StartAsync(split, s => s.AddSingleton<ILoggerProvider>(heard),
            "--Logging:LogLevel:Default=Trace", "--Logging:LogLevel:Microsoft.AspNetCore=Trace", "--Logging:LogLevel:Microsoft.EntityFrameworkCore=Trace", "--Logging:LogLevel:Grpc=Trace");
        using var api = await foyer.ApiAsync("parent");
        var alex = await foyer.SignInAsync("alex");

        var page = await PostAsync(alex, "/running/services/gateway", ("address", At), ("key", MockGateway.Key), ("alias", "mock"), ("sent", Near), ("title", ""), ("alias", ""), ("sent", ""), ("title", ""));
        Assert.Contains("Saved.", page);
        Assert.Contains(Near, page);
        Assert.DoesNotContain(MockGateway.Key, page);
        await Arrangement.SettleAsync();

        // Nothing is chosen or agreed to by being given, so nothing goes.
        Assert.Contains("Off", await TidyAsync(api));
        Assert.Empty(foyer.Gateway.Asked);
        await ChooseAsync(api, "home", "mock");
        await AgreeAsync(api, "alpha", Near);
        foyer.Gateway.Does = (_, _) => new("""{"best":"peas","count":1}""");
        Assert.Equal($"ready, peas, {Near}", await TidyAsync(api));
        Assert.Equal(MockGateway.Key, foyer.Gateway.Keys.Last());

        // Left empty, it's kept; and it's in nothing that can be read.
        await SaveAsync(api, At, "", Line("mock", Near));
        Assert.Equal($"ready, peas, {Near}", await TidyAsync(api));
        Assert.Equal(MockGateway.Key, foyer.Gateway.Keys.Last());
        foreach (var address in new[] { Api, "/v1/running/services", "/v1/running/changes", "/v1/running/settings", "/v1/settings", "/v1/models" }) Assert.DoesNotContain(MockGateway.Key, await api.GetStringAsync(address, Ct));
        foreach (var address in new[] { "/running", "/running/changes", "/running/services/gateway", "/settings" }) Assert.DoesNotContain(MockGateway.Key, await alex.GetStringAsync(address, Ct));
        Assert.DoesNotContain(MockGateway.Key, heard.Said);

        // Removed, nothing is asked again.
        (await api.DeleteAsync(Api, Ct)).EnsureSuccessStatusCode();
        var before = foyer.Gateway.Asked.Count;
        Assert.Contains("Off", await TidyAsync(api));
        Assert.Equal(before, foyer.Gateway.Asked.Count);
    }

    [Fact]
    public async Task What_was_agreed_never_covers_another_company_or_another_way_there()
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        foyer.Gateway.Does = (_, _) => new("""{"best":"peas","count":1}""");
        await SaveAsync(api, At, MockGateway.Key, Line("mock", Near), Line("far", Far));
        // Agreed to one at a time, while it's the one chosen.
        await ChooseAsync(api, "home", "far");
        await AgreeAsync(api, "alpha", Far);
        await ChooseAsync(api, "home", "mock");
        await AgreeAsync(api, "alpha", Near);
        async Task<string> ChosenAsync() => (await api.GetFromJsonAsync<JsonElement>("/v1/models", Ct)).GetProperty("model").GetString() ?? "";
        async Task<string> ModelsAsync() { await Arrangement.SettleAsync(); return await api.GetStringAsync("/v1/models", Ct); }

        // Another company behind the same name: not chosen any more, and agreeing to the old one says nothing of it.
        await SaveAsync(api, At, "", Line("mock", Third), Line("far", Far));
        Assert.Equal("", await ChosenAsync());
        Assert.Contains("NoModel", await TidyAsync(api));
        await ChooseAsync(api, "home", "mock");
        Assert.Contains("NotAgreed", await TidyAsync(api));
        Assert.Empty(foyer.Gateway.Asked);

        // Back to the words once agreed to is still a new yes: that one went with its model.
        await SaveAsync(api, At, "", Line("mock", Near), Line("far", Far));
        await ChooseAsync(api, "home", "mock");
        Assert.Contains("NotAgreed", await TidyAsync(api));
        Assert.Empty(foyer.Gateway.Asked);

        // One that didn't change keeps what was agreed of it.
        await ChooseAsync(api, "home", "far");
        Assert.Equal($"ready, peas, {Far}", await TidyAsync(api));

        // The same models at another address: the key is asked for again, and no yes holds.
        var refused = await PutAsync(api, Elsewhere, "", Line("mock", Near), Line("far", Far));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        await SaveAsync(api, Elsewhere, "sk-another-key", Line("mock", Near), Line("far", Far));
        await SaveAsync(api, At, MockGateway.Key, Line("mock", Near), Line("far", Far));
        var asked = foyer.Gateway.Asked.Count;
        Assert.Contains("Off", await TidyAsync(api));
        Assert.Equal(asked, foyer.Gateway.Asked.Count);
        Assert.Contains("\"model\":\"far\"", await ModelsAsync());

        // A new model is chosen nowhere.
        await SaveAsync(api, At, "", Line("mock", Near), Line("far", Far), Line("newest", Third));
        Assert.Equal("far", await ChosenAsync());
    }

    [Theory]
    [InlineData("http://127.0.0.1:4000")]
    [InlineData("http://localhost:4000")]
    [InlineData("http://[::1]:4000")]
    [InlineData("http://169.254.169.254/latest")]
    [InlineData("http://[fe80::1]:4000")]
    [InlineData("http://0.0.0.0:4000")]
    [InlineData("http://postgres:4000")]
    [InlineData("ftp://gateway.example")]
    [InlineData("http://somebody:pass@gateway.example")]
    public async Task An_address_Foyer_may_not_call_is_refused(string address)
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(api, address, "sk-made-up", Line("mock", Near))).StatusCode);
        Assert.Contains("\"kept\":false", (await api.GetStringAsync(Api, Ct)).Replace(" ", "", StringComparison.Ordinal));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task The_servers_files_win_until_theyre_emptied_and_can_be_copied_across_first(bool split)
    {
        var database = await services.NewDatabaseAsync();
        string[] files = [.. Arrangement.WithLumen, "--Lumen:Models:0:Alias=far", "--Lumen:Models:0:SentTo=" + Far];
        var first = await Arrangement.StartOnAsync(database, services, split, ["alpha", "gamma"], () => [new Alpha(), new Gamma()], null, [RunBy, .. files]);
        var keys = first.Keys;
        var carried = Directory.CreateTempSubdirectory("carried-").FullName;
        await using (first)
        {
            first.Gateway.Aliases = ["mock", "far"];
            first.Gateway.Does = (_, _) => new("""{"best":"peas","count":1}""");
            using var api = await first.ApiAsync("parent");
            var alex = await first.SignInAsync("alex");
            await AgreeAsync(api, "alpha", Near);
            Assert.Equal($"ready, peas, {Near}", await TidyAsync(api));

            var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/running/services/gateway", Ct));
            Assert.Contains("Keep these here instead", page);
            Assert.Contains("Lumen__LiteLlm__ApiKey", page);
            Assert.DoesNotContain(MockGateway.Key, page);
            Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(api, Elsewhere, "sk-made-up", Line("mock", Near))).StatusCode);

            page = await PostAsync(alex, "/running/services/gateway/keep");
            Assert.Contains("Foyer has its own copy", page);
            Assert.DoesNotContain(MockGateway.Key, page);
            foreach (var file in Directory.GetFiles(keys)) File.Copy(file, Path.Combine(carried, Path.GetFileName(file)));
        }

        // The lines gone from the files, on the same database and keys: as it was, and nothing to agree again.
        await using var second = await Arrangement.StartOnAsync(database, services, split, ["alpha", "gamma"], () => [new Alpha(), new Gamma()], null, [RunBy, "--DataProtection:KeysPath=" + carried]);
        second.Gateway.Aliases = ["mock", "far"];
        second.Gateway.Does = (_, _) => new("""{"best":"peas","count":1}""");
        using var after = await second.ApiAsync("parent");
        Assert.Equal($"ready, peas, {Near}", await TidyAsync(after));
        Assert.Equal(MockGateway.Key, second.Gateway.Keys.Last());
        var now = await after.GetStringAsync(Api, Ct);
        Assert.Contains(Far, now);
        Assert.DoesNotContain(MockGateway.Key, now);
        Directory.Delete(carried, true);
    }

    [Fact]
    public async Task Started_without_whats_on_pages_it_has_no_gateway_and_starts_whatever_is_kept()
    {
        var database = await services.NewDatabaseAsync();
        await using var foyer = await Arrangement.StartOnAsync(database, services, false, ["alpha"], () => [new Alpha()], null, [RunBy, "--Foyer:Settings:Ignore=true"]);
        using var api = await foyer.ApiAsync("parent");
        await SaveAsync(api, At, MockGateway.Key, Line("mock", Near));
        Assert.Contains("Off", await TidyAsync(api));
        Assert.Empty(foyer.Gateway.Asked);
    }

    [Fact]
    public async Task Try_it_says_whether_the_gateway_answered_and_never_the_key()
    {
        MockGateway? gateway = null;
        await using var foyer = await StartAsync(false, s => s.AddHttpClient("service-try").ConfigurePrimaryHttpMessageHandler(() => gateway!).SetHandlerLifetime(Timeout.InfiniteTimeSpan));
        gateway = foyer.Gateway;
        using var api = await foyer.ApiAsync("parent");
        async Task<string> TryAsync() => await (await api.PostAsJsonAsync(Api + ":try", new { }, Ct)).Content.ReadAsStringAsync(Ct);
        await SaveAsync(api, At, MockGateway.Key, Line("mock", Near));
        Assert.Contains("has every model listed here", await TryAsync());
        await SaveAsync(api, At, "", Line("absent", Near));
        Assert.Contains("no model there called absent", await TryAsync());
        await SaveAsync(api, Elsewhere, MockGateway.Key, Line("mock", Near));
        var down = await TryAsync();
        Assert.Contains("\"answered\":false", down.Replace(" ", "", StringComparison.Ordinal));
        Assert.DoesNotContain(MockGateway.Key, down);
        Assert.Empty(foyer.Gateway.Asked);
    }
}
