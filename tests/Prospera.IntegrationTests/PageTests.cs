using System.Net;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>Pages reach the API as the person signed in, and a failure tells the browser and the log nothing.</summary>
[Collection(ProsperaCollection.Name)]
public class PageTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_page_is_the_same_signin_as_the_api_and_no_name_is_logged()
    {
        var subject = ProsperaFixture.NewSubject();
        var name = ProsperaFixture.NewSubject("Quentin");
        using var api = await fixture.ApiClientAsync(ProsperaRoles.Member, subject);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = name });
        using var pages = await fixture.PageClientAsync(subject);

        Assert.Contains($">{name}, your menu<", await pages.GetStringAsync("/", Ct));
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Error_page_hides_details()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var response = await client.PostAsync("/_test/fail", new FormUrlEncodedContent([]), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong", body);
        Assert.DoesNotContain(nameof(InvalidOperationException), body);
        Assert.DoesNotContain(ProsperaFactory.FailureSecret, body);
        Assert.Contains(fixture.Factory.Logs.Lines, l => l.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(ProsperaFactory.FailureSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_missing_page_is_not_found()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var response = await client.GetAsync("/no-such-page", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("We couldn't find that page", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct)));
    }
}
