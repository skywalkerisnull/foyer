using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>What whoever runs the installation says a home may have and do (docs/design/homes-apart.md, 12a), in one container and in several.</summary>
public sealed partial class HomeMayTests(Services services)
{
    public static TheoryData<bool> Both => [false, true];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    private static async Task<string> SayAsync(Arrangement foyer, string words, int code = 0)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var said = new StringWriter();
        Assert.Equal(code, await HomesCommand.RunAsync(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), ["alpha", "beta"], scope.ServiceProvider.GetRequiredService<HomeDbContext>(), said, Ct));
        await Arrangement.SettleAsync();
        return said.ToString().Trim();
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_it_may_not_have_is_as_if_turned_off_and_nobody_there_can_turn_it_on(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (alex, api, home) = (await foyer.SignInAsync("alex"), await foyer.ApiAsync("parent"), foyer.Home);
        (await api.PostAsJsonAsync("/alpha/v1/notes", "kept", Ct)).EnsureSuccessStatusCode();
        Assert.Equal($"{home}  may do everything", await SayAsync(foyer, ""));
        Assert.Equal($"{home}  may not have alpha", await SayAsync(foyer, $"may {home} without alpha"));

        foreach (var path in new[] { "/alpha/notes", "/alpha/plan" }) Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("/alpha/v1/notes", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/beta/v1/costs", Ct)).StatusCode);
        Assert.False(await foyer.Front.Services.GetRequiredService<PartsStore>().IsOnAsync("alpha", Ct));
        Assert.DoesNotContain("href=\"/alpha/plan\"", await alex.GetStringAsync("/", Ct), StringComparison.Ordinal);

        var settings = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps", Ct));
        Assert.Contains(HomeMay.WithheldSays, settings, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"on-alpha\"", settings, StringComparison.Ordinal);
        Assert.Contains("id=\"on-beta\"", settings, StringComparison.Ordinal);
        var refused = await api.PutAsJsonAsync("/v1/parts/alpha", new { on = true }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Whoever runs Foyer decides this", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // What they had chosen, and recorded, is as it was.
        await SayAsync(foyer, $"may {home} everything");
        Assert.Contains("kept", await api.GetStringAsync("/alpha/v1/notes", Ct), StringComparison.Ordinal);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task One_that_may_only_look_reads_everything_and_changes_nothing(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (alex, api, home) = (await foyer.SignInAsync("alex"), await foyer.ApiAsync("parent"), foyer.Home);
        (await api.PostAsJsonAsync("/alpha/v1/notes", "before", Ct)).EnsureSuccessStatusCode();
        var page = await alex.GetStringAsync("/alpha/notes", Ct);
        Assert.DoesNotContain(HomeMay.LookSays, page, StringComparison.Ordinal);
        var token = TokenField().Match(page).Groups[1].Value;
        await SayAsync(foyer, $"may {home} only-look");

        // Said at the top of every page, one drawn in another container too.
        foreach (var path in new[] { "/", "/alpha/notes", "/settings" }) Assert.Contains(HomeMay.LookSays, await alex.GetStringAsync(path, Ct), StringComparison.Ordinal);
        Task<HttpResponseMessage> PostAsync(string to, string? change, params (string, string)[] fields)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]) };
            if (change is not null) request.Headers.Add(SentChanges.Header, change);
            return alex.SendAsync(request, Ct);
        }

        // A form left open, in words.
        var late = await PostAsync("/alpha/notes/add", null, ("text", "late"));
        Assert.Equal((HttpStatusCode.Forbidden, MayChange.Looking), (late.StatusCode, late.Headers.GetValues(RequestLimitsPipeline.Refused).Single()));
        Assert.Contains(HomeMay.LookSays, await late.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // The API, for a part here or elsewhere, and of Foyer itself.
        foreach (var refused in new[] { await api.PostAsJsonAsync("/alpha/v1/notes", "late", Ct), await api.PutAsJsonAsync("/v1/parts/alpha", new { on = false }, Ct), await api.PostAsJsonAsync("/v1/people", new { name = "Robin", role = 1 }, Ct) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var said = await refused.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
            Assert.Equal((9, HomeMay.LookSays), (said.GetProperty("code").GetInt32(), said.GetProperty("message").GetString()));
        }

        // What a phone wrote down stays on it, and does once it may.
        var change = Guid.NewGuid().ToString();
        var queued = (await PostAsync("/alpha/notes/add", change, ("text", "from a phone"))).Headers.Location!.OriginalString;
        Assert.Contains("keep=1", queued, StringComparison.Ordinal);

        // What only reads, and what's about who may look.
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/search", null, ("q", "before"), ("_handler", "search"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.PostAsJsonAsync("/v1/search", new { q = "before" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("/theme", null, ("theme", "dark"))).StatusCode);
        // Someone it isn't open to hears what they always did.
        Assert.Equal(HttpStatusCode.Forbidden, (await (await foyer.ApiAsync("child")).PutAsJsonAsync("/v1/parts/alpha", new { on = false }, Ct)).StatusCode);

        var notes = await api.GetStringAsync("/alpha/v1/notes", Ct);
        Assert.Contains("before", notes, StringComparison.Ordinal);
        Assert.DoesNotContain("late", notes, StringComparison.Ordinal);
        await SayAsync(foyer, $"may {home} everything");
        Assert.Equal("/alpha/notes", (await PostAsync("/alpha/notes/add", change, ("text", "from a phone"))).Headers.Location!.OriginalString);
        Assert.Contains("from a phone", await api.GetStringAsync("/alpha/v1/notes", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_said_from_outside_and_a_mistake_changes_nothing()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        var home = foyer.Home;
        Assert.Contains("There's no app called 'alhpa'", await SayAsync(foyer, $"may {home} without alhpa", 2), StringComparison.Ordinal);
        Assert.Contains("There's no home with that id", await SayAsync(foyer, $"may {Guid.NewGuid()} only-look", 2), StringComparison.Ordinal);
        foreach (var wrong in new[] { "may", $"may {home}", $"may {home} without", $"may {home} nothing", $"may {home} everything without alpha", "say" }) Assert.Contains("homes may <home>", await SayAsync(foyer, wrong, 2), StringComparison.Ordinal);
        Assert.Equal($"{home}  may do everything", await SayAsync(foyer, ""));
        Assert.Equal($"{home}  may only look, may not have alpha or beta", await SayAsync(foyer, $"may {home} only-look without beta alpha"));
        // In place of what was said.
        Assert.Equal($"{home}  may not have beta", await SayAsync(foyer, $"may {home} without beta"));
        // Another home's is another's.
        var store = foyer.Front.Services.GetRequiredService<PartsStore>();
        Assert.False((await store.MayAsync(Ct)).OnlyLook);
        Assert.Equal(["beta"], (await store.MayAsync(Ct)).Without);
    }

    /// <summary>What's on a home's own network can't be reached from a Foyer that holds many, so it isn't offered, and giving its address anyway is refused.</summary>
    [Fact]
    public async Task Where_there_are_many_homes_Home_Assistant_isnt_offered()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, "--Foyer:HomesUnder=homes.example");
        var (alex, api) = (await foyer.SignInAsync("alex"), await foyer.ApiAsync("parent"));
        Assert.DoesNotContain("home-assistant", await api.GetStringAsync("/v1/connections", Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("Home Assistant", await alex.GetStringAsync("/connections", Ct), StringComparison.Ordinal);
        var refused = await api.PutAsJsonAsync("/v1/connections/home-assistant", new { address = "http://192.0.2.10:8123", token = "made-up" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("this Foyer isn", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    /// <summary>One home at its worst is told to wait, in the words anyone else is.</summary>
    [Fact]
    public async Task Two_hundred_at_once_from_a_home_are_answered_a_few_at_a_time()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, "--Home:RequestsAtOnce=4", "--Alpha:Slow=1");
        using var api = await foyer.ApiAsync("parent");
        api.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.7");
        var all = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => api.GetAsync("/v1/people", Ct)));
        Assert.Contains(all, r => r.StatusCode == HttpStatusCode.OK);
        var away = all.Where(r => r.StatusCode == HttpStatusCode.TooManyRequests).ToList();
        Assert.True(away.Count > 50 && all.All(r => r.IsSuccessStatusCode || away.Contains(r)), $"{away.Count} were turned away");
        Assert.All(away, r => Assert.Equal(TimeSpan.FromSeconds(1), r.Headers.RetryAfter!.Delta));
        // And then none are left taken.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/v1/people", Ct)).StatusCode);
    }
}
