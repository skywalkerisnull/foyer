using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class PeopleApiTests(ProsperaFixture fixture)
{
    private Task<HttpClient> MemberAsync(string subject) => fixture.ApiClientAsync(ProsperaRoles.Member, subject);

    private static Task<GetMeResponse> MeAsync(HttpClient client) => client.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me");

    private static async Task<IReadOnlyList<Person>> PeopleAsync(HttpClient client) =>
        (await client.CallAsync<ListPeopleResponse>(HttpMethod.Get, "/prospera/v1/people")).People;

    private static Task<Person> CreateAsync(HttpClient client, string name) =>
        client.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = name });

    private static Task<HttpResponseMessage> LinkRawAsync(HttpClient client, LinkMeRequest request) =>
        client.CallRawAsync(HttpMethod.Post, "/prospera/v1/me:link", request);

    private static Task<Person> LinkAsync(HttpClient client, LinkMeRequest request) =>
        client.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", request);

    [Fact]
    public async Task Unlinked_member_sees_no_person_in_GetMe()
    {
        var subject = ProsperaFixture.NewSubject();
        using var client = await MemberAsync(subject);

        var me = await MeAsync(client);

        Assert.Null(me.Person);
        Assert.Equal(subject, me.SuggestedDisplayName);
        Assert.DoesNotContain(await PeopleAsync(client), p => p.DisplayName == subject);
    }

    [Fact]
    public async Task Linking_as_new_creates_one_person()
    {
        var name = ProsperaFixture.NewSubject("Alex");
        using var client = await MemberAsync(ProsperaFixture.NewSubject());
        var request = new LinkMeRequest { NewDisplayName = $"  {name} " };

        // A double click: both arrive at once, and one more after.
        var linked = await Task.WhenAll(LinkAsync(client, request), LinkAsync(client, request));
        var again = await LinkAsync(client, request);

        var person = Assert.Single(await PeopleAsync(client), p => p.DisplayName == name);
        Assert.True(person.HasSignIn);
        Assert.All([.. linked, again], p => Assert.Equal(person.Id, p.Id));
        Assert.Equal(person, (await MeAsync(client)).Person);
    }

    [Fact]
    public async Task Two_signins_cannot_link_to_one_person()
    {
        using var first = await MemberAsync(ProsperaFixture.NewSubject());
        using var second = await MemberAsync(ProsperaFixture.NewSubject());
        var person = await CreateAsync(first, ProsperaFixture.NewSubject("Sam"));
        Assert.False(person.HasSignIn);

        var linked = await LinkAsync(first, new LinkMeRequest { PersonId = person.Id });
        await LinkRawAsync(second, new LinkMeRequest { PersonId = person.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        Assert.True(linked.HasSignIn);
        Assert.Equal(person.Id, (await MeAsync(first)).Person.Id);
        Assert.Null((await MeAsync(second)).Person);
    }

    [Fact]
    public async Task Two_signins_choosing_one_person_at_once_link_one()
    {
        using var first = await MemberAsync(ProsperaFixture.NewSubject());
        using var second = await MemberAsync(ProsperaFixture.NewSubject());
        var person = await CreateAsync(first, ProsperaFixture.NewSubject("Sam"));
        var request = new LinkMeRequest { PersonId = person.Id };

        var answers = await Task.WhenAll(LinkRawAsync(first, request), LinkRawAsync(second, request));

        Assert.Single(answers, a => a.IsSuccessStatusCode);
        await Task.FromResult(answers.Single(a => !a.IsSuccessStatusCode)).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task A_linked_signin_cannot_become_someone_else()
    {
        using var client = await MemberAsync(ProsperaFixture.NewSubject());
        var other = await CreateAsync(client, ProsperaFixture.NewSubject("Sam"));
        var me = await LinkAsync(client, new LinkMeRequest { NewDisplayName = "Alex" });

        await LinkRawAsync(client, new LinkMeRequest { PersonId = other.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        Assert.Equal(me.Id, (await MeAsync(client)).Person.Id);
    }

    [Fact]
    public async Task Unlinking_lets_the_signin_choose_again()
    {
        using var client = await MemberAsync(ProsperaFixture.NewSubject());
        var wrong = await LinkAsync(client, new LinkMeRequest { NewDisplayName = "Wrong" });
        var right = await CreateAsync(client, ProsperaFixture.NewSubject("Alex"));

        var unlinked = await client.CallAsync<Person>(HttpMethod.Post, $"/prospera/v1/people/{wrong.Id}:unlink", new UnlinkPersonRequest { Version = wrong.Version });
        Assert.False(unlinked.HasSignIn);
        Assert.Null((await MeAsync(client)).Person);

        await LinkAsync(client, new LinkMeRequest { PersonId = right.Id });
        Assert.Equal(right.Id, (await MeAsync(client)).Person.Id);
    }

    /// <summary>Otherwise one adult could unlink another and sign in as them.</summary>
    [Fact]
    public async Task Nobody_can_unlink_anyone_else_or_take_their_place()
    {
        using var alex = await MemberAsync(ProsperaFixture.NewSubject());
        using var sam = await MemberAsync(ProsperaFixture.NewSubject("sam"));
        using var stranger = await MemberAsync(ProsperaFixture.NewSubject("stranger"));
        var me = await LinkAsync(alex, new LinkMeRequest { NewDisplayName = "Alex" });
        var other = await LinkAsync(sam, new LinkMeRequest { NewDisplayName = "Sam" });

        foreach (var client in new[] { alex, stranger })
        {
            await client.CallRawAsync(HttpMethod.Post, $"/prospera/v1/people/{other.Id}:unlink", new UnlinkPersonRequest { Version = other.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
            await client.CallRawAsync(HttpMethod.Delete, $"/prospera/v1/people/{other.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        }

        await alex.CallAsync<Person>(HttpMethod.Post, $"/prospera/v1/people/{me.Id}:unlink", new UnlinkPersonRequest { Version = me.Version });
        await LinkRawAsync(alex, new LinkMeRequest { PersonId = other.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal(other.Id, (await MeAsync(sam)).Person.Id);
    }

    [Fact]
    public async Task Person_with_a_signin_cannot_be_deleted()
    {
        using var client = await MemberAsync(ProsperaFixture.NewSubject());
        var linked = await LinkAsync(client, new LinkMeRequest { NewDisplayName = "Alex" });
        var spare = await CreateAsync(client, ProsperaFixture.NewSubject("Sam"));

        await client.CallRawAsync(HttpMethod.Delete, $"/prospera/v1/people/{linked.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await client.CallAsync<DeletePersonResponse>(HttpMethod.Delete, $"/prospera/v1/people/{spare.Id}");

        var ids = (await PeopleAsync(client)).Select(p => p.Id).ToList();
        Assert.Contains(linked.Id, ids);
        Assert.DoesNotContain(spare.Id, ids);
        await client.CallRawAsync(HttpMethod.Delete, $"/prospera/v1/people/{spare.Id}").AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task Renaming_from_a_stale_version_is_refused()
    {
        using var client = await MemberAsync(ProsperaFixture.NewSubject());
        var opened = await CreateAsync(client, "Before");
        var url = $"/prospera/v1/people/{opened.Id}:rename";

        var renamed = await client.CallAsync<Person>(HttpMethod.Post, url, new RenamePersonRequest { DisplayName = "After", Version = opened.Version });
        var refusal = await client.CallRawAsync(HttpMethod.Post, url, new RenamePersonRequest { DisplayName = "Late", Version = opened.Version })
            .AssertRefusedAsync(StatusCode.Aborted);

        Assert.Equal("This changed since you opened it.", refusal.GetProperty("message").GetString());
        Assert.NotEqual(opened.Version, renamed.Version);
        Assert.Equal(renamed, Assert.Single(await PeopleAsync(client), p => p.Id == opened.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two\nlines")]
    public async Task A_name_that_cannot_be_shown_is_a_field_error(string name)
    {
        using var client = await MemberAsync(ProsperaFixture.NewSubject());

        var created = await client.CallRawAsync(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = name }).AssertRefusedAsync(StatusCode.InvalidArgument);
        var linked = await LinkRawAsync(client, new LinkMeRequest { NewDisplayName = name }).AssertRefusedAsync(StatusCode.InvalidArgument);

        Assert.Equal("display_name", Field(created));
        Assert.Equal("new_display_name", Field(linked));

        static string? Field(System.Text.Json.JsonElement json) =>
            json.GetProperty("details")[0].GetProperty("fieldViolations")[0].GetProperty("field").GetString();
    }

    [Fact]
    public async Task Choosing_nobody_or_an_unknown_person_is_refused()
    {
        using var client = await MemberAsync(ProsperaFixture.NewSubject());

        await LinkRawAsync(client, new LinkMeRequest()).AssertRefusedAsync(StatusCode.InvalidArgument);
        await LinkRawAsync(client, new LinkMeRequest { PersonId = "nobody" }).AssertRefusedAsync(StatusCode.InvalidArgument);
        await LinkRawAsync(client, new LinkMeRequest { PersonId = Guid.NewGuid().ToString() }).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task An_unexpected_failure_answers_and_logs_no_details()
    {
        // Longer than the column that holds it, so the save itself fails.
        var subject = ProsperaFixture.NewSubject(new string('x', 300));
        var name = ProsperaFixture.NewSubject("Quentin");
        using var client = await MemberAsync(subject);

        using var response = await LinkRawAsync(client, new LinkMeRequest { NewDisplayName = name });

        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong.", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains(fixture.Factory.Logs.Lines, l => l.Contains("LinkMe failed", StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(subject, StringComparison.Ordinal) || l.Contains(name, StringComparison.Ordinal));
    }
}
