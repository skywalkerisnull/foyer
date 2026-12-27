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

        Assert.Contains($">{name}<", await pages.GetStringAsync("/prospera/profile", Ct));
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(name, StringComparison.Ordinal));
    }
}
