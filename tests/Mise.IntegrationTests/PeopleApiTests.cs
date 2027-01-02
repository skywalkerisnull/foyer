using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Mise.IntegrationTests;

[Collection(MiseCollection.Second)]
public class PeopleApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    // Names must be unique in the shared household, and the first word is what claiming matches on.
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<List<string>> FieldViolationsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return body["details"]!.AsArray()
            .SelectMany(d => d!["fieldViolations"]?.AsArray() ?? [])
            .Select(v => v!["field"]!.GetValue<string>())
            .ToList();
    }

    private static string Text(JsonNode node, string name) => node[name]?.GetValue<string>() ?? "";
    private static bool Flag(JsonNode node, string name) => node[name]?.GetValue<bool>() ?? false;
    private static List<string> Foods(JsonNode node, string name) => node[name]?.AsArray().Select(f => f!.GetValue<string>()).ToList() ?? [];

    private static async Task<JsonNode> CreateAsync(HttpClient parent, object person) =>
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/people", person, Ct));

    private static async Task<JsonNode> ClaimAsync(HttpClient client) =>
        await ReadAsync(await client.PostAsJsonAsync("/mise/v1/people:claim", new { }, Ct));

    [Fact]
    public async Task No_allergies_isnt_the_same_as_nobody_has_said()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var name = "Juno" + Tag();
        var person = await CreateAsync(parent, new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 0.5 });
        Assert.False(Flag(person, "allergiesSaid"));
        async Task<JsonNode> ChangeAsync(object to) => await ReadAsync(await parent.PutAsJsonAsync("/mise/v1/people/" + Text(person, "id"), to, Ct));

        // None.
        Assert.True(Flag(await ChangeAsync(new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 0.5, allergiesSaid = true }), "allergiesSaid"));
        // From an app that doesn't know of it: as it was.
        Assert.True(Flag(await ChangeAsync(new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75 }), "allergiesSaid"));
        Assert.False(Flag(await ChangeAsync(new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, allergiesSaid = false }), "allergiesSaid"));
        // One given is said, whatever else is.
        Assert.True(Flag(await ChangeAsync(new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, allergies = new[] { "sesame" }, allergiesSaid = false }), "allergiesSaid"));
    }

    [Fact]
    public async Task Asking_who_eats_makes_a_first_sign_in_one_of_them()
    {
        var name = "New" + Guid.NewGuid().ToString("N")[..8];
        var people = JsonNode.Parse(await (await fixture.ApiClientAsync("parent", name)).GetStringAsync("/mise/v1/people", TestContext.Current.CancellationToken))!["people"]!.AsArray();
        Assert.Single(people, p => p!["isMe"]?.GetValue<bool>() == true);
    }

    [Fact]
    public async Task Parents_create_update_and_delete_people()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var name = $"Ivo{Tag()}";

        var created = await CreateAsync(parent, new { name = $" {name} ", role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, allergies = new[] { " Peanuts ", "peanuts" }, age = 9 });
        var id = Text(created, "id");
        Assert.Equal(name, Text(created, "name"));
        Assert.Equal("HOUSEHOLD_ROLE_CHILD", Text(created, "role"));
        Assert.Equal(0.75, created["portion"]!.GetValue<double>());
        Assert.Equal(["Peanuts"], Foods(created, "allergies"));
        Assert.InRange(created["avatarColour"]!.GetValue<int>(), 1, 5);
        Assert.Equal(9, created["age"]!.GetValue<int>());
        Assert.False(Flag(created, "signedIn"));

        var updated = await ReadAsync(await parent.PutAsJsonAsync($"/mise/v1/people/{id}",
            new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 1, dislikes = new[] { "mushrooms" }, avatarColour = 0 }, Ct));
        Assert.Equal(1, updated["portion"]!.GetValue<double>());
        Assert.Equal(created["avatarColour"]!.GetValue<int>(), updated["avatarColour"]!.GetValue<int>());
        Assert.Empty(Foods(updated, "allergies"));
        Assert.Equal(["mushrooms"], Foods(updated, "dislikes"));

        var listed = (await ReadAsync(await parent.GetAsync("/mise/v1/people", Ct)))["people"]!.AsArray();
        Assert.Contains(listed, p => Text(p!, "id") == id);
        var roles = listed.Select(p => Text(p!, "role")).ToList();
        Assert.True(roles.SkipWhile(r => r == "HOUSEHOLD_ROLE_PARENT").All(r => r != "HOUSEHOLD_ROLE_PARENT"), "Parents come first.");

        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync($"/mise/v1/people/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await parent.GetAsync($"/mise/v1/people/{id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Names_are_unique_ignoring_case()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var name = $"Ivo{Tag()}";
        await CreateAsync(parent, new { name, role = "HOUSEHOLD_ROLE_PARENT", portion = 1 });

        var again = await parent.PostAsJsonAsync("/mise/v1/people", new { name = name.ToLowerInvariant(), role = "HOUSEHOLD_ROLE_PARENT", portion = 1 }, Ct);

        Assert.Equal(["name"], await FieldViolationsAsync(again));
    }

    [Fact]
    public async Task Children_read_people_but_cannot_change_them()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var id = Text(await CreateAsync(parent, new { name = $"Ivo{Tag()}", role = "HOUSEHOLD_ROLE_PARENT", portion = 1 }), "id");

        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/mise/v1/people", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync($"/mise/v1/people/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/mise/v1/people", new { name = $"Kid{Tag()}", role = "HOUSEHOLD_ROLE_CHILD", portion = 0.5 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync($"/mise/v1/people/{id}", new { name = "Renamed", role = "HOUSEHOLD_ROLE_PARENT", portion = 1 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync($"/mise/v1/people/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync($"/mise/v1/people/{id}:unlink", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await (await fixture.ApiClientAsync(null)).GetAsync("/mise/v1/people", Ct)).StatusCode);
    }

    [Fact]
    public async Task Portion_must_be_one_of_the_four()
    {
        var parent = await fixture.ApiClientAsync("parent");

        var response = await parent.PostAsJsonAsync("/mise/v1/people", new { name = $"Ivo{Tag()}", role = "HOUSEHOLD_ROLE_CHILD", portion = 0.6 }, Ct);

        Assert.Equal(["portion"], await FieldViolationsAsync(response));
    }

    [Fact]
    public async Task Claiming_twice_returns_the_same_person()
    {
        var client = await fixture.ApiClientAsync("parent", $"Ivo{Tag()}");

        var first = await ClaimAsync(client);
        var second = await ClaimAsync(client);

        Assert.Equal(Text(first, "id"), Text(second, "id"));
    }

    [Fact]
    public async Task Claiming_with_no_match_creates_a_person_from_the_sign_in()
    {
        var name = $"Zia{Tag()}";

        var claimed = await ClaimAsync(await fixture.ApiClientAsync("child", name));

        Assert.Equal(name, Text(claimed, "name"));
        Assert.Equal("HOUSEHOLD_ROLE_CHILD", Text(claimed, "role"));
        Assert.Equal(0.75, claimed["portion"]!.GetValue<double>());
        Assert.InRange(claimed["avatarColour"]!.GetValue<int>(), 1, 5);
        Assert.True(Flag(claimed, "isMe"));
    }

    /// <summary>Whoever signs in next with somebody's first name isn't them, with their allergies and votes, until an adult says so.</summary>
    [Fact]
    public async Task Nobody_becomes_somebody_already_here_by_their_name()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var name = $"Ivo{Tag()}";
        var known = await CreateAsync(parent, new { name, role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, allergies = new[] { "peanuts" } });
        var client = await fixture.ApiClientAsync("child", name);

        var made = await ClaimAsync(client);
        Assert.NotEqual(Text(known, "id"), Text(made, "id"));
        Assert.Equal($"{name} 2", Text(made, "name"));
        Assert.False(Flag(await ReadAsync(await parent.GetAsync($"/mise/v1/people/{Text(known, "id")}", Ct)), "signedIn"));

        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/people/{Text(known, "id")}:link", new { fromPersonId = Text(made, "id") }, Ct));
        var linked = await ClaimAsync(client);
        Assert.Equal(Text(known, "id"), Text(linked, "id"));
        Assert.True(Flag(linked, "signedIn") && Flag(linked, "isMe"));
    }

    [Fact]
    public async Task An_unlinked_person_is_not_claimed_by_name_again()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var name = $"Ivo{Tag()}";
        var client = await fixture.ApiClientAsync("parent", name);
        var first = await ClaimAsync(client);

        var unlinked = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/people/{Text(first, "id")}:unlink", new { }, Ct));
        Assert.False(Flag(unlinked, "signedIn"));
        Assert.Equal("", Text(unlinked, "signInName"));

        var second = await ClaimAsync(client);
        Assert.NotEqual(Text(first, "id"), Text(second, "id"));
        Assert.Equal($"{name} 2", Text(second, "name"));
    }

    [Fact]
    public async Task Link_moves_a_sign_in_to_another_person()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var signIn = await fixture.ApiClientAsync("parent", $"Ivo{Tag()}");
        var a = await ClaimAsync(signIn);
        var b = await CreateAsync(parent, new { name = $"Bea{Tag()}", role = "HOUSEHOLD_ROLE_PARENT", portion = 1 });

        var linked = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/people/{Text(b, "id")}:link", new { fromPersonId = Text(a, "id") }, Ct));

        Assert.True(Flag(linked, "signedIn"));
        Assert.False(Flag(await ReadAsync(await parent.GetAsync($"/mise/v1/people/{Text(a, "id")}", Ct)), "signedIn"));
        Assert.Equal(Text(b, "id"), Text(await ClaimAsync(signIn), "id"));

        // The other way round is refused: A has no sign-in to move now, and B already has one.
        var refused = await parent.PostAsJsonAsync($"/mise/v1/people/{Text(b, "id")}:link", new { fromPersonId = Text(a, "id") }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task Merge_keeps_one_person_with_both_lists_of_foods_and_the_sign_in()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var a = await CreateAsync(parent, new { name = $"Ana{Tag()}", role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, allergies = new[] { "peanuts" } });
        var subject = $"Bo{Tag()}";
        var b = await ClaimAsync(await fixture.ApiClientAsync("child", subject));
        await ReadAsync(await parent.PutAsJsonAsync($"/mise/v1/people/{Text(b, "id")}",
            new { name = Text(b, "name"), role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, dislikes = new[] { "olives" } }, Ct));

        var merged = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/people/{Text(a, "id")}:merge", new { otherId = Text(b, "id") }, Ct));

        Assert.Equal(Text(a, "id"), Text(merged, "id"));
        Assert.True(Flag(merged, "signedIn"));
        Assert.Equal(subject, Text(merged, "signInName"));
        Assert.Equal(["peanuts"], Foods(merged, "allergies"));
        Assert.Equal(["olives"], Foods(merged, "dislikes"));
        Assert.Equal(HttpStatusCode.NotFound, (await parent.GetAsync($"/mise/v1/people/{Text(b, "id")}", Ct)).StatusCode);
        Assert.Equal(Text(a, "id"), Text(await ClaimAsync(await fixture.ApiClientAsync("child", subject)), "id"));
    }

    [Fact]
    public async Task Merging_two_signed_in_people_is_refused()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var a = await ClaimAsync(await fixture.ApiClientAsync("parent", $"Ivo{Tag()}"));
        var b = await ClaimAsync(await fixture.ApiClientAsync("parent", $"Bea{Tag()}"));

        var response = await parent.PostAsJsonAsync($"/mise/v1/people/{Text(a, "id")}:merge", new { otherId = Text(b, "id") }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Both have a sign-in. Unlink one first.", Text(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!, "message"));
        Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync($"/mise/v1/people/{Text(b, "id")}", Ct)).StatusCode);
    }

    [Fact]
    public async Task You_cannot_remove_yourself()
    {
        var me = await fixture.ApiClientAsync("parent", $"Ivo{Tag()}");
        var mine = await ClaimAsync(me);
        var other = await CreateAsync(me, new { name = $"Bea{Tag()}", role = "HOUSEHOLD_ROLE_PARENT", portion = 1 });

        var delete = await me.DeleteAsync($"/mise/v1/people/{Text(mine, "id")}", Ct);
        var merge = await me.PostAsJsonAsync($"/mise/v1/people/{Text(other, "id")}:merge", new { otherId = Text(mine, "id") }, Ct);

        foreach (var response in new[] { delete, merge })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("You can't remove yourself.", Text(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!, "message"));
        }

        Assert.Equal(HttpStatusCode.OK, (await me.GetAsync($"/mise/v1/people/{Text(mine, "id")}", Ct)).StatusCode);
    }

    [Fact]
    public async Task An_age_is_kept_as_the_year_they_were_born()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var id = Text(await CreateAsync(parent, new { name = $"Ivo{Tag()}", role = "HOUSEHOLD_ROLE_CHILD", portion = 0.75, age = 9 }), "id");
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Mise.Server.Data.MiseDbContext>();
            var person = await db.People.FindAsync([Guid.Parse(id)], Ct);
            person!.BirthYear = (short)(person.BirthYear!.Value - 2); // two years on
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(11, (await ReadAsync(await parent.GetAsync($"/mise/v1/people/{id}", Ct)))["age"]!.GetValue<int>());
    }
}
