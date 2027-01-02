using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Foyer.Tests;

/// <summary>The household's own tables, filled in beside <c>home.people</c> and what a deploy does to those already here (ADR-0014).</summary>
public sealed class HouseholdRecordsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The deploy: two people are here from the version before, which knew nothing of these tables. They stay themselves, with everything they've been given.</summary>
    [Fact]
    public async Task Those_already_here_stay_themselves_with_everything_theyve_been_given()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await foyer.SignInAsync("alex");
        await foyer.SignInAsync("child-robin");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await SqlAsync(data, "INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'beta', name = 'alex', now() FROM home.people");
        // As the version before left it: none of what's new.
        await SqlAsync(data, "DELETE FROM home.sign_ins; DELETE FROM home.memberships; DELETE FROM home.households; UPDATE home.people SET signed_in_as_adult = NULL WHERE name = 'alex'");
        var before = await PeopleAsync(data);

        await foyer.StopOneAsync("foyer");
        await foyer.StartOneAsync("foyer");

        Assert.Equal(before, await PeopleAsync(data));
        Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.households"));
        Assert.Equal("alex:1,child-robin:2", await SqlAsync(data, "SELECT string_agg(p.name || ':' || m.kind, ',' ORDER BY p.name) FROM home.people p JOIN home.memberships m ON m.person_id = p.id"));
        Assert.Equal("2", await SqlAsync(data, "SELECT count(*) FROM home.people p JOIN home.sign_ins s ON s.person_id = p.id AND s.subject = p.subject WHERE s.issuer IS NULL AND s.object_id IS NULL AND NOT s.unconfirmed"));

        // Their next sign-in says who vouches for them. They're the same two people, and nobody new.
        await foyer.SignInAsync("alex");
        await foyer.SignInAsync("child-robin");
        Assert.Equal(before, await PeopleAsync(data));
        Assert.Equal(services.Issuer, await SqlAsync(data, "SELECT string_agg(DISTINCT issuer, ',') FROM home.sign_ins"));

        // Started again, nothing is made twice.
        await foyer.StopOneAsync("foyer");
        await foyer.StartOneAsync("foyer");
        Assert.Equal("1 2 2", await SqlAsync(data, "SELECT (SELECT count(*) FROM home.households) || ' ' || (SELECT count(*) FROM home.memberships) || ' ' || (SELECT count(*) FROM home.sign_ins)"));
    }

    /// <summary>However it came to be there. What Foyer begins as it starts is done in the one home there is, and would be done in the first for both: see CurrentHomeTests.No_second_home_while_foyer_starts_in_the_one.</summary>
    [Fact]
    public async Task A_second_home_stops_foyer_from_starting()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await foyer.StopOneAsync("foyer");
        await SqlAsync(data, "INSERT INTO home.households (id, name, created_at) VALUES (gen_random_uuid(), 'Another', now())");
        Assert.Contains("more than one home", (await Assert.ThrowsAsync<InvalidOperationException>(() => foyer.StartOneAsync("foyer"))).Message, StringComparison.Ordinal);
        await SqlAsync(data, "DELETE FROM home.households WHERE name = 'Another'");
        await foyer.StartOneAsync("foyer");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Everyone_added_or_signed_in_has_a_place_in_the_one_household(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        using var api = await foyer.ApiAsync("parent");
        (await api.PostAsJsonAsync("/v1/people", new { name = "Pat", role = "HOUSEHOLD_ROLE_CHILD" }, Ct)).EnsureSuccessStatusCode();
        await foyer.SignInAsync("sam");
        Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.households"));
        Assert.Equal("Pat:2,sam:1", await SqlAsync(data, "SELECT string_agg(p.name || ':' || m.kind, ',' ORDER BY p.name) FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.name IN ('Pat', 'sam')"));
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.sign_ins s JOIN home.people p ON p.id = s.person_id WHERE p.name = 'Pat'"));
        Assert.Equal(services.Issuer, await SqlAsync(data, "SELECT s.issuer FROM home.sign_ins s JOIN home.people p ON p.id = s.person_id AND p.subject = s.subject WHERE p.name = 'sam'"));
    }

    [Fact]
    public async Task A_birth_year_and_never_signing_in_are_an_adults_to_say_and_stay_until_changed()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var api = await foyer.ApiAsync("parent");
        async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string path, object person)
        {
            var answer = await api.SendAsync(new HttpRequestMessage(method, path) { Content = JsonContent.Create(person) }, Ct);
            return (answer.StatusCode, JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Ct)).RootElement);
        }

        var (_, baby) = await SendAsync(HttpMethod.Post, "/v1/people", new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD", birthYear = 2025, neverSignsIn = true });
        var path = "/v1/people/" + baby.GetProperty("id").GetString();
        Assert.Equal((2025, true), (baby.GetProperty("birthYear").GetInt32(), baby.GetProperty("neverSignsIn").GetBoolean()));

        // An app from before they were asked about says nothing of them.
        var (_, same) = await SendAsync(HttpMethod.Put, path, new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD" });
        Assert.Equal((2025, true), (same.GetProperty("birthYear").GetInt32(), same.GetProperty("neverSignsIn").GetBoolean()));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, path, new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD", birthYear = 1500 })).Status);

        // Somebody of that name signing in isn't the baby.
        await foyer.SignInAsync("robin");
        var people = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().ToList();
        Assert.False(people.Single(p => p.GetProperty("name").GetString() == "Robin").GetProperty("hasSignIn").GetBoolean());
        var signsIn = people.Single(p => p.GetProperty("name").GetString() == "robin 2");
        Assert.True(signsIn.GetProperty("hasSignIn").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/v1/people/" + signsIn.GetProperty("id").GetString(), new { name = "robin 2", role = "HOUSEHOLD_ROLE_ADULT", neverSignsIn = true })).Status);

        var (_, cleared) = await SendAsync(HttpMethod.Put, path, new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD", birthYear = 0, neverSignsIn = false });
        Assert.Equal((0, false), (cleared.GetProperty("birthYear").GetInt32(), cleared.GetProperty("neverSignsIn").GetBoolean()));
    }

    /// <summary>Everything of a person's but when their row last changed.</summary>
    private static Task<string> PeopleAsync(NpgsqlDataSource data) => SqlAsync(data,
        "SELECT string_agg(p.name || '=' || p.id || ' ' || p.subject || ' ' || p.role || ' ' || p.colour || ' ' || (SELECT string_agg(a.what || a.allowed, ',') FROM home.person_access a WHERE a.person_id = p.id), ';' ORDER BY p.name) FROM home.people p");

    private static async Task<string> SqlAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }
}
