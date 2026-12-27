using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>Who gets in: nobody without a token, nobody without the role, and only health checks without either.</summary>
[Collection(ProsperaCollection.Name)]
public class AccessTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/prospera/v1/me")]
    [InlineData("/prospera/v1/people")]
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

        using var response = await client.GetAsync("/prospera/v1/people", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// A real provider's id token has the issuer, audience and role of an access token, and signing out puts it in an address. The
    /// mock one gives scopes to neither token or to both, so a sign-in without them stands for the id token.
    /// </summary>
    [Fact]
    public async Task With_a_required_scope_an_id_token_is_no_access_token()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:MockSignIn", "false").UseSetting("Auth:InventedData", "false").UseSetting("Auth:RequiredScope", "access_as_user").UseSetting("Auth:Audience", "prospera-web"));
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        using var signOut = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync("/denied"), "/signout"), Ct);
        var idToken = QueryHelpers.ParseQuery(signOut.Headers.Location!.Query)["id_token_hint"].Single();
        using var api = factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new("Bearer", idToken);

        using var withoutScope = await api.GetAsync("/prospera/v1/accounts", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutScope.StatusCode);
    }

    [Fact]
    public async Task With_a_required_scope_the_api_and_the_pages_work()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Auth:MockSignIn", "false").UseSetting("Auth:InventedData", "false").UseSetting("Auth:RequiredScope", "access_as_user"));
        using var api = factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.AccessTokenAsync("access_as_user", ProsperaFixture.NewSubject()));
        var username = ProsperaFixture.NewSubject("scoped");
        await fixture.LinkAsync(username);
        using var browser = await ProsperaFixture.PageClientAsync(factory, username);

        using var accounts = await api.GetAsync("/prospera/v1/accounts", Ct);
        using var page = await browser.GetAsync("/prospera/accounts", Ct);

        Assert.Equal(HttpStatusCode.OK, accounts.StatusCode);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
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
