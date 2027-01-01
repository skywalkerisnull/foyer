using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.StandIns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer.Tests;

/// <summary>Foyer's client at Google, given on a page by whoever runs Foyer (ADR-0009): who may, that the secret only goes in, and that a change holds at once.</summary>
public sealed class GoogleClientTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RunBy = "--Foyer:RunBy=alex,test-parent";
    private const string Id = "000000000000-made-up.apps.googleusercontent.com", Another = "111111111111-made-up.apps.googleusercontent.com";
    private const string Secret = "made-up-secret-kept-quiet", Newer = "made-up-secret-newer";
    private const string Api = "/v1/running/google-client";

    public static TheoryData<bool> Both => new(false, true);

    private Task<Arrangement> StartAsync(bool split = false, params string[] extra) => Arrangement.StartAsync(services, split, null, [RunBy, .. extra]);

    private static async Task<string> PostAsync(HttpClient browser, string to, params (string, string)[] fields)
    {
        var token = Regex.Match(await browser.GetStringAsync("/connections", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var answer = await browser.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
        return WebUtility.HtmlDecode(answer.Headers.Location is { } there ? await browser.GetStringAsync(there, Ct) : await answer.Content.ReadAsStringAsync(Ct));
    }

    private static Task<string> SaveAsync(HttpClient browser, string id, string secret) => PostAsync(browser, "/running/google", ("client", id), ("secret", secret));

    private static async Task<object?> AskAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct) is var said && said is DBNull ? null : said;
    }

    /// <summary>To Google and back, as a browser goes.</summary>
    private static async Task<string> ConnectAsync(HttpClient browser)
    {
        var there = await ConnectionTests.OnwardAsync(browser, "/connections/google");
        var asked = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(there.Query);
        var back = await browser.GetAsync($"/connections/google/callback?code=made-up&state={Uri.EscapeDataString(asked["state"].ToString())}", Ct);
        Assert.Contains("done=connected", back.Headers.Location!.OriginalString);
        return asked["client_id"].ToString();
    }

    private static async Task<string> GoogleSectionAsync(HttpClient browser) =>
        WebUtility.HtmlDecode(Regex.Match(await browser.GetStringAsync("/connections", Ct), "<section aria-labelledby=\"google\".*?</section>", RegexOptions.Singleline).Value);

    [Theory, MemberData(nameof(Both))]
    public async Task Given_on_the_page_it_is_used_at_once_and_the_secret_only_goes_in(bool split)
    {
        var heard = new Listener();
        var traced = new ConcurrentBag<string>();
        using var traces = new ActivityListener
        {
            ShouldListenTo = _ => true, Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => traced.Add(a.DisplayName + " " + string.Join(' ', a.TagObjects.Select(t => t.Value))),
        };
        ActivitySource.AddActivityListener(traces);
        await using var foyer = await Arrangement.StartAsync(services, split, null, null, s => s.AddSingleton<ILoggerProvider>(heard), RunBy,
            "--Logging:LogLevel:Default=Trace", "--Logging:LogLevel:Microsoft.AspNetCore=Trace", "--Logging:LogLevel:Microsoft.EntityFrameworkCore=Trace", "--Logging:LogLevel:Grpc=Trace");
        var (alex, sam) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"));
        var before = await alex.GetStringAsync("/connections", Ct);
        Assert.Contains("href=\"/running/google\"", before);
        Assert.Empty(await GoogleSectionAsync(sam));

        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/running/google", Ct));
        Assert.Contains("/connections/google/callback</code>", page);
        Assert.Contains("https://www.googleapis.com/auth/calendar.calendarlist.readonly</code>", page);
        Assert.Contains("https://www.googleapis.com/auth/calendar.events.owned.readonly</code>", page);

        var saved = await SaveAsync(alex, Id, Secret);
        Assert.Contains("Saved. It's in use now.", saved);
        Assert.DoesNotContain(Secret, saved);
        Assert.Contains(Id, saved);
        Assert.Contains("Connect Google Calendar", await GoogleSectionAsync(sam));
        Assert.Equal(Id, await ConnectAsync(sam));
        Assert.Contains(foyer.Outside.GoogleTokenRequests, r => r.Contains($"client_secret={Secret}", StringComparison.Ordinal));
        Assert.Contains("One person has connected.", await alex.GetStringAsync("/running/google", Ct));

        // Nowhere that it could be read again.
        using var api = await foyer.ApiAsync("parent");
        foreach (var address in new[] { Api, "/v1/running/changes", "/v1/running/settings", "/v1/settings", "/v1/connections" }) Assert.DoesNotContain(Secret, await api.GetStringAsync(address, Ct));
        foreach (var address in new[] { "/running", "/running/google", "/running/changes", "/connections" }) Assert.DoesNotContain(Secret, await alex.GetStringAsync(address, Ct));
        Assert.DoesNotContain(Secret, (string)(await AskAsync(foyer, "SELECT secret FROM home.connections WHERE service = 'google-client'"))!);
        Assert.Equal(0L, await AskAsync(foyer, $"SELECT count(*) FROM home.setting_changes WHERE coalesce(value, '') || coalesce(value_before, '') LIKE '%made-up%'"));
        // The log was listening, down to what was written to the database.
        Assert.Contains(heard.Said, s => s.Contains("INSERT INTO home.connections", StringComparison.Ordinal));
        Assert.NotEmpty(traced);
        Assert.DoesNotContain(heard.Said, s => s.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(traced, s => s.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Only_whoever_runs_foyer_by_page_or_api_and_no_assistant()
    {
        await using var foyer = await StartAsync();
        var (sam, robin) = (await foyer.SignInAsync("sam"), await foyer.SignInAsync("child-robin"));
        using var child = await foyer.ApiAsync("child");
        using var helper = await foyer.AssistantAsync("parent");
        using var nobody = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = foyer.Address };
        var given = new { clientId = Id, clientSecret = Secret };

        foreach (var (who, refused) in new[] { (child, HttpStatusCode.Forbidden), (helper, HttpStatusCode.Unauthorized), (nobody, HttpStatusCode.Unauthorized) })
        {
            Assert.Equal(refused, (await who.GetAsync(Api, Ct)).StatusCode);
            Assert.Equal(refused, (await who.PutAsJsonAsync(Api, given, Ct)).StatusCode);
            Assert.Equal(refused, (await who.DeleteAsync(Api, Ct)).StatusCode);
        }

        // An adult who doesn't run Foyer, a child and someone signed out get neither the page nor its posts.
        foreach (var other in new[] { sam, robin, nobody })
        {
            Assert.NotEqual(HttpStatusCode.OK, (await other.GetAsync("/running/google", Ct)).StatusCode);
        }

        foreach (var other in new[] { sam, robin })
        {
            var token = Regex.Match(await other.GetStringAsync("/connections", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["client"] = Id, ["secret"] = Secret });
            var answer = await other.PostAsync("/running/google", form, Ct);
            Assert.True(answer.StatusCode == HttpStatusCode.Forbidden || answer.Headers.Location?.OriginalString.Contains("done=", StringComparison.Ordinal) != true);
            Assert.DoesNotContain("running/google", await other.GetStringAsync("/connections", Ct));
        }

        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.connections WHERE service = 'google-client'"));
    }

    [Fact]
    public async Task Another_client_asks_everyone_to_connect_again()
    {
        await using var foyer = await StartAsync();
        var (alex, sam) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"));
        await SaveAsync(alex, Id, Secret);
        await ConnectAsync(sam);

        // Another id without its secret is refused, and nothing is changed.
        var refused = await SaveAsync(alex, Another, "");
        Assert.Contains("Give this client ID's secret too.", refused);
        Assert.Contains($"value=\"{Another}\"", refused);
        // The same id keeps its secret, and a new secret for it leaves people connected.
        await SaveAsync(alex, Id, "");
        await SaveAsync(alex, Id, Newer);
        Assert.Contains("Working.", await GoogleSectionAsync(sam));

        await SaveAsync(alex, Another, Secret);
        var asked = await GoogleSectionAsync(sam);
        Assert.Contains("Needs connecting again.", asked);
        Assert.Contains("Connect Google Calendar again", asked);
        Assert.Equal(Another, await ConnectAsync(sam));

        var removed = await PostAsync(alex, "/running/google/remove");
        Assert.Contains("Removed.", removed);
        var gone = await GoogleSectionAsync(sam);
        Assert.Contains("isn't set up at the moment", gone);
        Assert.Contains("Needs connecting again.", gone);
        Assert.DoesNotContain("Connect Google Calendar again", gone);
        Assert.Contains("Disconnect", gone);

        var changes = WebUtility.HtmlDecode(await alex.GetStringAsync("/running/changes", Ct));
        foreach (var said in new[] { ">Set, by", ">Secret changed, by", ">Changed, by", ">Removed, by" }) Assert.Contains(said, changes);
    }

    [Theory]
    [InlineData("made-up", Secret, "ends in .apps.googleusercontent.com")]
    [InlineData("made up.apps.googleusercontent.com", Secret, "ends in .apps.googleusercontent.com")]
    [InlineData(".apps.googleusercontent.com", Secret, "ends in .apps.googleusercontent.com")]
    [InlineData(Id, "two words", "has no spaces")]
    [InlineData(Id, "", "secret too")]
    public async Task What_cant_be_googles_is_refused_without_saying_it_back(string id, string secret, string says)
    {
        await using var foyer = await StartAsync();
        using var api = await foyer.ApiAsync("parent");
        var answer = await api.PutAsJsonAsync(Api, new { clientId = id, clientSecret = secret }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        var why = await answer.Content.ReadAsStringAsync(Ct);
        Assert.Contains(says, why);
        if (secret.Length > 0) Assert.DoesNotContain(secret, why);
        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.connections"));
    }

    [Theory]
    [InlineData(true, "--Google:ClientId=000000000000-files.apps.googleusercontent.com", "--Google:ClientSecret=made-up-in-files")]
    [InlineData(false, "--Google:ClientId=000000000000-files.apps.googleusercontent.com")]
    public async Task What_the_servers_files_say_wins_and_the_page_is_locked(bool set, params string[] files)
    {
        await using var foyer = await StartAsync(split: false, files);
        var alex = await foyer.SignInAsync("alex");
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/running/google", Ct));
        Assert.Contains("so it can't be changed here", page);
        Assert.DoesNotContain("name=\"secret\"", page);
        Assert.DoesNotContain("made-up-in-files", page);
        using var api = await foyer.ApiAsync("parent");
        var client = await api.GetFromJsonAsync<JsonElement>(Api, Ct);
        Assert.Equal((true, set), (client.GetProperty("inFiles").GetBoolean(), client.GetProperty("set").GetBoolean()));
        var answer = await api.PutAsJsonAsync(Api, new { clientId = Id, clientSecret = Secret }, Ct);
        Assert.Contains("server's files", WebUtility.HtmlDecode(Regex.Unescape(await answer.Content.ReadAsStringAsync(Ct))));
        Assert.False(answer.IsSuccessStatusCode);
        Assert.False((await api.DeleteAsync(Api, Ct)).IsSuccessStatusCode);
        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.connections"));
    }

    internal sealed class Listener : ILoggerProvider, ILogger
    {
        public ConcurrentBag<string> Said { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Said.Add($"{formatter(state, exception)} {exception}");
    }
}
