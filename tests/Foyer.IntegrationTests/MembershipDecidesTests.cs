using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Home;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>Who's in a home and as what: the lower of their membership and their sign-in (ADR-0014, step 7), at their next request.</summary>
public sealed class MembershipDecidesTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>As if it had been said in another container, so it takes as long as it may to be heard of.</summary>
    private static async Task SetAsync(Arrangement foyer, string name, string what)
    {
        await SqlAsync(foyer, $"UPDATE home.memberships m SET {what} FROM home.people p WHERE p.id = m.person_id AND p.name = '{name}'");
        await Arrangement.SettleAsync();
    }

    private static async Task<HttpStatusCode> AtAsync(HttpClient who, string path)
    {
        using var answer = await who.GetAsync(path, Ct);
        // Kept out, a page goes to the one that says so, not round by the provider again.
        if (answer.StatusCode == HttpStatusCode.Redirect) Assert.Equal("/denied", answer.Headers.Location!.IsAbsoluteUri ? answer.Headers.Location.AbsolutePath : answer.Headers.Location.OriginalString.Split('?')[0]);
        return answer.StatusCode;
    }

    /// <summary>What somebody gets of the home: "adult", "child" or "nobody", by a page that's for adults, one that's for everyone, and a part's own.</summary>
    private static async Task<string> IsAsync(HttpClient who) => (await AtAsync(who, "/people/new"), await AtAsync(who, "/people"), await AtAsync(who, "/alpha/plan")) switch
    {
        (HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK) => "adult",
        (HttpStatusCode.Redirect, HttpStatusCode.OK, HttpStatusCode.OK) => "child",
        (HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.Redirect) => "nobody",
        var other => other.ToString(),
    };

    private static async Task<HttpResponseMessage> SayRoleAsync(HttpClient api, string name, string role)
    {
        var person = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);
        return await api.PutAsJsonAsync("/v1/people/" + person.GetProperty("id").GetString(), new { name, role = "HOUSEHOLD_ROLE_" + role, colour = person.GetProperty("colour").GetInt32() }, Ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_pair_of_membership_and_sign_in_gives_the_lower(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (sam, robin) = (await foyer.SignInAsync("sam"), await foyer.SignInAsync("child-robin"));
        Assert.Equal(("adult", "child"), (await IsAsync(sam), await IsAsync(robin)));
        foreach (var (kind, adults, childs) in new[] { (2, "child", "child"), (1, "adult", "child"), (3, "nobody", "nobody") })
        {
            await SetAsync(foyer, "sam", $"kind = {kind}");
            await SetAsync(foyer, "child-robin", $"kind = {kind}");
            Assert.Equal((kind, adults, childs), (kind, await IsAsync(sam), await IsAsync(robin)));
        }

        // Signing in again as an adult doesn't make them one.
        await SetAsync(foyer, "sam", "kind = 2");
        Assert.Equal("child", await IsAsync(await foyer.SignInAsync("sam")));
        Assert.Equal("2 2 false", await SqlAsync(foyer, "SELECT m.kind || ' ' || p.role || ' ' || p.signed_in_as_adult FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.name = 'sam'"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Somebody_whose_membership_is_over_is_out_at_their_next_request(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (alex, sam) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"));
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/v1/people/me/access", Ct)).StatusCode);
        foreach (var name in new[] { "sam", "Test" })
        {
            // By the server's own day, which is the home's or the one beside it: two days either way is clear of both.
            await SetAsync(foyer, name, "ends_on = current_date + 2");
        }

        Assert.Equal("adult", await IsAsync(sam));
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/v1/people", Ct)).StatusCode);

        foreach (var name in new[] { "sam", "Test" }) await SetAsync(foyer, name, "ends_on = current_date - 2");
        // In a browser.
        Assert.Equal("nobody", await IsAsync(sam));
        // In a page that's open, which asks for a piece of itself.
        foreach (var path in new[] { "/people", "/alpha/plan" })
        {
            using var piece = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "HX-Request", "true" } } };
            using var refused = await sam.SendAsync(piece, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.DoesNotContain("alex", await refused.Content.ReadAsStringAsync(Ct));
        }

        // With a token, of the home and of a part.
        foreach (var path in new[] { "/v1/people", "/v1/people/me/access", "/alpha/v1/notes" }) Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync(path, Ct)).StatusCode);
        // Nor does signing in again let them in, or give the place back.
        Assert.Equal("nobody", await IsAsync(await foyer.SignInAsync("sam")));
        Assert.Equal("true", await SqlAsync(foyer, "SELECT (ends_on < current_date)::text FROM home.memberships m JOIN home.people p ON p.id = m.person_id WHERE p.name = 'sam'"));
        Assert.Equal("adult", await IsAsync(alex));
    }

    [Fact]
    public async Task Somebody_with_no_membership_gets_no_name_page_or_count()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var (alex, sam) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"));
        await foyer.SignInAsync("child-robin");
        await SqlAsync(foyer, "DELETE FROM home.memberships m USING home.people p WHERE p.id = m.person_id AND p.name = 'sam'");
        await Arrangement.SettleAsync();
        foreach (var who in new[] { sam, await foyer.SignInAsync("sam") })
        {
            Assert.Equal("nobody", await IsAsync(who));
            var denied = await who.GetStringAsync("/denied", Ct);
            foreach (var theirs in new[] { "alex", "child-robin", "/alpha", "/people" }) Assert.DoesNotContain(theirs, denied);
            foreach (var path in new[] { "/", "/attention", "/settings", "/people/me" }) Assert.NotEqual(HttpStatusCode.OK, (await who.GetAsync(path, Ct)).StatusCode);
        }

        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.memberships m JOIN home.people p ON p.id = m.person_id WHERE p.name = 'sam'"));
        Assert.Equal("adult", await IsAsync(alex));
    }

    [Fact]
    public async Task An_adult_says_whos_an_adult_and_the_last_one_stays()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/v1/people/me/access", Ct)).StatusCode);
        var robin = await foyer.SignInAsync("child-robin");
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/v1/people/me/access", Ct)).StatusCode);

        // Alone, they can't make themselves a child, and a child can't say anything of it.
        using (var refused = await SayRoleAsync(api, "Test", "CHILD"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("Somebody has to be an adult here", await refused.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await SayRoleAsync(child, "child-robin", "ADULT")).StatusCode);
        // An adult here, with a child's sign-in: still a child, and the page says why.
        (await SayRoleAsync(api, "child-robin", "ADULT")).EnsureSuccessStatusCode();
        Assert.Equal("child", await IsAsync(robin));
        Assert.Contains("\"signsInAsChild\":true", (await api.GetStringAsync("/v1/people", Ct)).Replace(" ", "", StringComparison.Ordinal));
        // Nor do they count as the other adult.
        Assert.Equal(HttpStatusCode.BadRequest, (await SayRoleAsync(api, "Test", "CHILD")).StatusCode);

        // Another adult: made a child, they are one at once, and made an adult again as well.
        var sam = await foyer.SignInAsync("sam");
        Assert.Equal("adult", await IsAsync(sam));
        (await SayRoleAsync(api, "sam", "CHILD")).EnsureSuccessStatusCode();
        Assert.Equal("child", await IsAsync(sam));
        Assert.Equal(HttpStatusCode.BadRequest, (await SayRoleAsync(api, "Test", "CHILD")).StatusCode);
        (await SayRoleAsync(api, "sam", "ADULT")).EnsureSuccessStatusCode();
        Assert.Equal("adult", await IsAsync(sam));

        // With another who has signed in as one, they may step back.
        await foyer.SignInAsync("sam");
        (await SayRoleAsync(api, "Test", "CHILD")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await SayRoleAsync(api, "sam", "CHILD")).StatusCode);
        Assert.Equal("1", await SqlAsync(foyer, "SELECT count(*) FROM home.people WHERE subject IS NOT NULL AND signed_in_as_adult"));
    }

    [Fact]
    public async Task Two_adults_making_each_other_a_child_at_once_leave_one()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var api = await foyer.ApiAsync("parent");
        using var helper = await foyer.ApiAsync("person");
        (await api.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        (await helper.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        await Task.WhenAll(SayRoleAsync(api, "tests", "CHILD"), SayRoleAsync(helper, "Test", "CHILD"));
        Assert.Equal("1", await SqlAsync(foyer, "SELECT count(*) FROM home.memberships m JOIN home.people p ON p.id = m.person_id WHERE m.kind = 1 AND p.signed_in_as_adult"));
    }

    [Fact]
    public async Task Once_its_over_nothing_goes_on_without_them()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await foyer.SignInAsync("alex");
        await foyer.SignInAsync("sam");
        await SqlAsync(foyer, "INSERT INTO home.person_access SELECT id, 'beta', true, now() FROM home.people");
        await SetAsync(foyer, "sam", "ends_on = current_date - 2");
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("foyer").Services.CreateAsyncScope();
        await MembershipsOver.RunAsync(scope.ServiceProvider, DateOnly.FromDateTime(DateTime.UtcNow), Ct);
        Assert.Equal("alex:true,sam:", await SqlAsync(foyer, "SELECT string_agg(name || ':' || coalesce(signed_in_as_adult::text, ''), ',' ORDER BY name) FROM home.people"));
        Assert.Equal("alex", await SqlAsync(foyer, "SELECT string_agg(p.name, ',') FROM home.person_access a JOIN home.people p ON p.id = a.person_id WHERE a.what = 'beta'"));
    }
}
