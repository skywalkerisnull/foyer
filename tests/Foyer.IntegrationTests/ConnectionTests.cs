using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Connections;
using Foyer.StandIns;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary>ADR-0009: outside services, connected in one place.</summary>
public sealed partial class ConnectionTests(Services services)
{
    private const string House = "http://192.168.1.20:8123";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    private static async Task<JsonElement> ReadAsync(HttpClient http, string id) =>
        (await http.GetFromJsonAsync<JsonElement>("/v1/connections", Ct)).GetProperty("connections").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);

    private static async Task<string> StateAsync(HttpClient http, string id) => (await ReadAsync(http, id)).GetProperty("state").GetString()!["CONNECTION_STATE_".Length..];

    private static Task<HttpResponseMessage> ConnectHouseAsync(HttpClient http, string token = Outside.HouseToken, string address = House) =>
        http.PutAsJsonAsync("/v1/connections/home-assistant", new { address, token }, Ct);

    internal static async Task<HttpResponseMessage> PostAsync(HttpClient browser, string to, params (string, string)[] fields)
    {
        var token = Field().Match(await browser.GetStringAsync("/connections", Ct)).Groups[1].Value;
        return await browser.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
    }

    /// <summary>Presses a button that leads to another site, and says where: the answer is a page that moves on there, not a redirect.</summary>
    internal static async Task<Uri> OnwardAsync(HttpClient browser, string to)
    {
        var answer = await PostAsync(browser, to);
        Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("no-store", answer.Headers.CacheControl?.ToString());
        var page = await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return new(System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(page, "<meta http-equiv=\"refresh\" content=\"0;url=([^\"]+)\"").Groups[1].Value));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Field();

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_asks_the_house_wherever_it_runs(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        await using var scope = foyer.Of("alpha").Services.CreateAsyncScope();
        var house = scope.ServiceProvider.GetRequiredService<IHomeAssistant>();
        Assert.False(await house.IsConnectedAsync(Ct));
        Assert.Null(await house.StateAsync("sensor.garden", Ct));

        var answer = await ConnectHouseAsync(parent);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("Our place", await answer.Content.ReadAsStringAsync(Ct));
        Assert.Equal(("18.5", "°C"), await house.StateAsync("sensor.garden", Ct) is { } s ? (s.State, s.Unit) : default);
        Assert.Null(await house.StateAsync("sensor.nothing", Ct));
        Assert.Null(await house.StateAsync("../config", Ct));
        Assert.True(await house.TellAsync("timer_done", new Dictionary<string, string> { ["name"] = "Pasta" }, Ct));
        Assert.Contains(("/api/events/foyer_timer_done", """{"name":"Pasta"}"""), foyer.Outside.Heard);
        Assert.DoesNotContain(foyer.Outside.Heard, h => h.Path.Contains("nothing.", StringComparison.Ordinal));

        // Not answering, it's tried again each time and comes right by itself.
        foyer.Outside.Answering = false;
        Assert.Null(await house.StateAsync("sensor.garden", Ct));
        Assert.False(await house.TellAsync("timer_done", new Dictionary<string, string>(), Ct));
        Assert.Equal("NOT_ANSWERING", await StateAsync(parent, "home-assistant"));
        foyer.Outside.Answering = true;
        Assert.NotNull(await house.StateAsync("sensor.garden", Ct));
        Assert.Equal("WORKING", await StateAsync(parent, "home-assistant"));

        // Its token taken back there, it isn't tried again until someone sees to it.
        foyer.Outside.HouseTokenGood = false;
        Assert.Null(await house.StateAsync("sensor.garden", Ct));
        Assert.Equal("NEEDS_AGAIN", await StateAsync(parent, "home-assistant"));
        Assert.False(await house.IsConnectedAsync(Ct));
        foyer.Outside.HouseTokenGood = true;
        await ConnectHouseAsync(parent);
        Assert.NotNull(await house.StateAsync("sensor.garden", Ct));

        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync("/v1/connections/home-assistant", Ct)).StatusCode);
        Assert.Null(await house.StateAsync("sensor.garden", Ct));
    }

    [Fact]
    public async Task The_house_is_kept_only_if_it_answers_and_its_token_never_comes_out()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        foreach (var (address, token) in new[] { (House, "wrong"), ("http://192.168.1.30", Outside.HouseToken), ("http://192.168.1.31", Outside.HouseToken), ("nonsense://x", Outside.HouseToken), (House, ""), (House, "two\r\nlines") })
        {
            var refused = await ConnectHouseAsync(parent, token, address);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal("NOT_CONNECTED", await StateAsync(parent, "home-assistant"));
        await ConnectHouseAsync(parent);
        var browser = await foyer.SignInAsync("alex");
        foreach (var said in new[] { await parent.GetStringAsync("/v1/connections", Ct), await browser.GetStringAsync("/connections", Ct) })
        {
            Assert.Contains("Our place", said);
            Assert.DoesNotContain(Outside.HouseToken, said);
        }

        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var kept = data.CreateCommand("SELECT secret FROM home.connections");
        Assert.DoesNotContain("good-token", (string)(await kept.ExecuteScalarAsync(Ct))!);

        // A child has no say in the house's.
        using var child = await foyer.ApiAsync("child");
        Assert.DoesNotContain("Our place", await child.GetStringAsync("/v1/connections", Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await ConnectHouseAsync(child)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await child.DeleteAsync("/v1/connections/home-assistant", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await child.PostAsJsonAsync("/v1/connections/home-assistant/test", new { }, Ct)).StatusCode);
    }

    /// <summary>Prospera's bank feeds are linked to for whoever may open it, and nobody else learns that there are any.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Bank_feeds_are_linked_to_only_for_someone_who_can_open_prospera(bool split)
    {
        const string link = "href=\"/prospera/bank-feeds\"";
        await using var foyer = await Money(split, "bank-feeds.v1");
        var (alex, gran, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("gran"), await foyer.SignInAsync("child-robin"));
        using var api = await foyer.ApiAsync("parent");
        var people = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("id").GetString()!);
        Assert.Contains(link, await gran.GetStringAsync("/connections", Ct));
        await api.PatchAsJsonAsync($"/v1/people/{people["gran"]}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = false } }, Ct);
        await Arrangement.SettleAsync();

        Assert.Contains(link, await alex.GetStringAsync("/connections", Ct));
        foreach (var other in new[] { gran, robin }) Assert.DoesNotContain("Bank feeds", await other.GetStringAsync("/connections", Ct));

        // An older Prospera beside a newer Foyer has no such page.
        await using var older = await Money(split, "something-else.v1");
        Assert.DoesNotContain("Bank feeds", await (await older.SignInAsync("alex")).GetStringAsync("/connections", Ct));

        Task<Arrangement> Money(bool apart, string publishes) => Arrangement.StartAsync(services, apart, ["alpha", "prospera"], () =>
            [new Alpha(), new Beta { Info = new("prospera", "Prospera", "Money", "prospera", "green", [new("/prospera/week", "This week", "home")], [publishes], AdultsOnly: true) }], null);
    }

    /// <summary>Its odd answers, and its refusals of one thing, are nothing said; a page's pieces may all ask at once.</summary>
    [Fact]
    public async Task The_house_never_fails_a_page_that_asks()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        // Pressed twice, or by two people: connected once, and nobody's told it failed.
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ConnectHouseAsync(parent)))) Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var house = scope.ServiceProvider.GetRequiredService<IHomeAssistant>();
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => house.StateAsync("sensor.garden", Ct))), Assert.NotNull);
        foreach (var odd in new[] { "[]", "{}", """{"state":3,"last_changed":"2026-12-27T08:00:00+00:00"}""", """{"state":"on","last_changed":"yesterday"}""", "not json" })
        {
            foyer.Outside.OddState = odd;
            Assert.Null(await house.StateAsync("sensor.garden", Ct));
        }

        foyer.Outside.OddState = """{"state":"on","attributes":{"unit_of_measurement":5},"last_changed":"2026-12-27T08:00:00+00:00"}""";
        Assert.Null((await house.StateAsync("sensor.garden", Ct))!.Unit);
        foyer.Outside.HouseUserMayTell = false;
        Assert.False(await house.TellAsync("timer_done", new Dictionary<string, string>(), Ct));
        Assert.NotNull(await house.StateAsync("sensor.garden", Ct));
        Assert.Equal("WORKING", await StateAsync(parent, "home-assistant"));
    }

    /// <summary>To Microsoft and back, as a browser goes. The mock provider stands in for it.</summary>
    internal static async Task<Uri> AgreeAsync(HttpClient browser, string account = "alex")
    {
        var sent = await PostAsync(browser, "/connections/microsoft-365");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Contains("Calendars.Read", sent.Headers.Location!.Query);
        Assert.Contains("code_challenge_method=S256", sent.Headers.Location.Query);
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var agreed = await provider.PostAsync(sent.Headers.Location, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = account }), Ct);
        return agreed.Headers.Location!;
    }

    [Fact]
    public async Task Someones_microsoft_account_is_theirs_alone()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var (alex, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"));
        // A parent's account, still signed in at Microsoft on the family's tablet, isn't a child's to connect.
        Assert.Contains("another%20account", (await robin.GetAsync(await AgreeAsync(robin), Ct)).Headers.Location!.OriginalString);
        Assert.Contains("NOT_CONNECTED", await (await foyer.ApiAsync("child")).GetStringAsync("/v1/connections", Ct));
        var back = await AgreeAsync(alex);
        // Brought back by someone else, or in another browser, it connects nothing.
        Assert.Contains("error=", (await robin.GetAsync(back, Ct)).Headers.Location!.OriginalString);
        Assert.Contains("done=connected", (await alex.GetAsync(back, Ct)).Headers.Location!.OriginalString);
        Assert.Contains("sam@example.com", await alex.GetStringAsync("/connections", Ct));
        Assert.DoesNotContain("sam@example.com", await robin.GetStringAsync("/connections", Ct));
        // Once only.
        Assert.Contains("error=", (await alex.GetAsync(back, Ct)).Headers.Location!.OriginalString);

        // Used later with what was kept, and a new one kept in its place.
        Assert.Contains("done=tested", (await PostAsync(alex, "/connections/test", ("id", "microsoft-365"))).Headers.Location!.OriginalString);
        Assert.Contains(foyer.Outside.TokenRequests, r => r.Contains("grant_type=refresh_token", StringComparison.Ordinal));
        Assert.Contains("Working.", await alex.GetStringAsync("/connections", Ct));
        // An access token refused before its time is replaced, not taken for the end of it.
        foyer.Outside.GraphRefuses = 0;
        var asked = foyer.Outside.TokenRequests.Count;
        await using (var scope = foyer.Front.Services.CreateAsyncScope())
        {
            var (store, microsoft) = (scope.ServiceProvider.GetRequiredService<ConnectionStore>(), scope.ServiceProvider.GetRequiredService<Microsoft365Link>());
            await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
            await using var whose = data.CreateCommand("SELECT person_id FROM home.connections");
            var connection = (await store.FindAsync(ConnectionStore.Microsoft365, (Guid)(await whose.ExecuteScalarAsync(Ct))!, Ct))!;
            (await microsoft.GetAsync(connection, "me/calendars", Ct)).Dispose();
            Assert.Equal(asked, foyer.Outside.TokenRequests.Count);
            foyer.Outside.GraphRefuses = 1;
            (await microsoft.GetAsync(connection, "me/calendars", Ct)).Dispose();
            Assert.Equal(asked + 1, foyer.Outside.TokenRequests.Count);
        }

        Assert.Contains("Working.", await alex.GetStringAsync("/connections", Ct));
        foyer.Outside.RefreshRefused = "temporarily_unavailable";
        await PostAsync(alex, "/connections/test", ("id", "microsoft-365"));
        Assert.Contains("Not answering.", await alex.GetStringAsync("/connections", Ct));
        // Taken back at Microsoft.
        foyer.Outside.RefreshRefused = "invalid_grant";
        await PostAsync(alex, "/connections/test", ("id", "microsoft-365"));
        var page = await alex.GetStringAsync("/connections", Ct);
        Assert.Contains("Needs connecting again.", page);
        Assert.Contains("Connect again", page);

        // Another of theirs' to test or remove isn't there to find.
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(robin, "/connections/test", ("id", "microsoft-365"))).StatusCode);
        await PostAsync(robin, "/connections/disconnect", ("id", "microsoft-365"));
        Assert.Contains("sam@example.com", await alex.GetStringAsync("/connections", Ct));
        await PostAsync(alex, "/connections/disconnect", ("id", "microsoft-365"));
        Assert.DoesNotContain("sam@example.com", await alex.GetStringAsync("/connections", Ct));
    }

    /// <summary>Whoever set it up needs Microsoft's code to put it right, and never the sentence with it, which can name someone.</summary>
    [Theory]
    [InlineData("""{"error":"invalid_request","error_description":"AADSTS9002327: for alex@example.com","error_codes":[9002327]}""", "under \"Web\". Its code is AADSTS9002327.")]
    [InlineData("""{"error":"invalid_client","error_description":"AADSTS700027: for alex@example.com","error_codes":[700027]}""", "Its code is AADSTS700027.")]
    [InlineData("""{"error":"invalid_client","error_codes":["x"]}""", "Microsoft didn't accept the connection.")]
    public async Task Why_microsoft_refused_is_said(string answer, string said)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        foyer.Outside.CodeRefused = answer;
        var back = Uri.UnescapeDataString((await alex.GetAsync(await AgreeAsync(alex), Ct)).Headers.Location!.OriginalString);
        Assert.EndsWith(said, back);
        Assert.DoesNotContain("example.com", back);
    }

    [Fact]
    public async Task Saying_no_at_microsoft_or_making_up_an_answer_connects_nothing()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        await PostAsync(alex, "/connections/microsoft-365");
        Assert.Equal("/connections", (await alex.GetAsync("/connections/microsoft-365/callback?error=access_denied&state=x", Ct)).Headers.Location!.OriginalString);
        Assert.Contains("error=", (await alex.GetAsync("/connections/microsoft-365/callback?code=made-up&state=x", Ct)).Headers.Location!.OriginalString);
        var stranger = foyer.NewBrowser();
        Assert.EndsWith("/authorize", (await stranger.GetAsync("/connections/microsoft-365/callback?code=a&state=b", Ct)).Headers.Location!.AbsolutePath);
        Assert.Contains("NOT_CONNECTED", await (await foyer.ApiAsync("parent")).GetStringAsync("/v1/connections", Ct));
    }
}
