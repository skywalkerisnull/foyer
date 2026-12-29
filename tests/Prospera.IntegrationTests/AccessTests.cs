using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>Who gets in: nobody without a token, nobody without the role, and only health checks without either.</summary>
public class AccessTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/prospera/v1/me")]
    [InlineData("/prospera/v1/people")]
    [InlineData("/prospera/v1/bank-feeds")]
    [InlineData("/prospera/v1/bank-feed-providers")]
    [InlineData("/prospera/v1/no-such-route")]
    public async Task No_token_is_401(string url)
    {
        using var client = await fixture.ApiClientAsync(null);

        using var response = await client.GetAsync(url, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("/prospera/v1/me")]
    [InlineData("/prospera/v1/people")]
    [InlineData("/prospera/v1/bank-feeds")]
    [InlineData("/prospera/v1/bank-feed-providers")]
    public async Task No_role_is_403(string url)
    {
        using var client = await fixture.ApiClientAsync(ProsperaFixture.NoRole);

        using var response = await client.GetAsync(url, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_cookie_does_not_open_the_api()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var response = await client.GetAsync("/prospera/v1/people", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
