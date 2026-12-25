using System.Net;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>Who gets in: nobody without a token, nobody without the role, and only health checks without either.</summary>
[Collection(ProsperaCollection.Name)]
public class AccessTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/v1/me")]
    [InlineData("/v1/people")]
    [InlineData("/v1/no-such-route")]
    public async Task No_token_is_401(string url)
    {
        using var client = await fixture.ApiClientAsync(null);

        using var response = await client.GetAsync(url, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("/v1/me")]
    [InlineData("/v1/people")]
    public async Task No_role_is_403(string url)
    {
        using var client = await fixture.ApiClientAsync(ProsperaFixture.NoRole);

        using var response = await client.GetAsync(url, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_is_public_and_says_nothing_else(string url)
    {
        using var client = await fixture.ApiClientAsync(null);

        using var response = await client.GetAsync(url, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_page_without_the_role_is_denied()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject("norole"));

        using var home = await client.GetAsync("/", Ct);
        using var denied = await client.GetAsync("/denied", Ct);

        Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
        Assert.Equal("/denied", home.Headers.Location!.AbsolutePath);
        var html = await denied.ReadHtmlAsync();
        Assert.Contains("You don't have access", html);
        using var signOut = await client.SendAsync(Pages.FormRequest(html, "/signout"), Ct);
        Assert.StartsWith(fixture.Issuer, signOut.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cookie_does_not_open_the_api()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var response = await client.GetAsync("/v1/people", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Signing_out_needs_the_forms_token()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var forged = await client.PostAsync("/signout", new FormUrlEncodedContent([]), Ct);
        using var home = await client.GetAsync("/", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
    }
}
