using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary>How long a browser session lasts, and what happens when it ends.</summary>
[Collection(ProsperaCollection.Name)]
public class SessionTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Expired_token_on_a_page_get_signs_in_again_and_returns()
    {
        var clock = new ShiftedClock();
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var username = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(username);
        using var client = await ProsperaFixture.PageClientAsync(factory, username);

        // The mock provider's tokens last an hour, well inside the 12-hour cap.
        clock.Ahead = TimeSpan.FromMinutes(59);
        using var during = await client.GetAsync("/?month=2026-11", Ct);
        clock.Ahead = TimeSpan.FromMinutes(61);
        using var after = await client.GetAsync("/?month=2026-11", Ct);

        Assert.Equal(HttpStatusCode.OK, during.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.StartsWith(fixture.Issuer, after.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);

        clock.Ahead = TimeSpan.Zero; // the provider's own clock never moved
        using var signedIn = await ProsperaFixture.CompleteSignInAsync(client, after, username);
        Assert.Equal("/?month=2026-11", signedIn.Headers.Location!.OriginalString);
        using var back = await client.GetAsync(signedIn.Headers.Location, Ct);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_after_expiry_saves_nothing_and_says_so(bool htmx)
    {
        var clock = new ShiftedClock();
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var username = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(username);
        using var client = await ProsperaFixture.PageClientAsync(factory, username);
        var page = await client.ReadPageAsync("/people/add?from=here");
        var tooLate = ProsperaFixture.NewSubject("too-late");

        clock.Ahead = TimeSpan.FromMinutes(61);
        var post = Pages.FormRequest(page, "/people/add", ("display_name", tooLate));
        if (htmx) post.Headers.Add("HX-Request", "true");
        var answer = await client.SendAsync(post, Ct);
        if (htmx)
        {
            Assert.Equal("/people?from=here", answer.Headers.GetValues("HX-Redirect").Single());
            answer = await client.GetAsync("/people?from=here", Ct);
        }

        clock.Ahead = TimeSpan.Zero;
        using var signedIn = await ProsperaFixture.CompleteSignInAsync(client, answer, username);
        Assert.Equal("/people?from=here", signedIn.Headers.Location!.OriginalString);
        var back = await client.ReadPageAsync("/people?from=here");
        var next = await client.ReadPageAsync("/people");

        Assert.Contains("<p>You were signed out, so that change wasn't saved.</p>", back);
        Assert.DoesNotContain(tooLate, back);
        Assert.DoesNotContain("You were signed out", next);
        answer.Dispose();
    }

    [Fact]
    public async Task Signing_out_after_the_session_ended_goes_to_the_provider()
    {
        using var client = fixture.Factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        using var response = await client.PostAsync("/signout", new FormUrlEncodedContent([]), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(fixture.Issuer + "/endsession", response.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_the_api_rejects_signs_in_again()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient<ProsperaApiClient>().AddHttpMessageHandler(() => new BadToken())));
        using var client = await ProsperaFixture.PageClientAsync(factory, ProsperaFixture.NewSubject());

        using var response = await client.GetAsync("/?month=2026-11", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(fixture.Issuer, response.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_session_keeps_no_refresh_token_and_ends_with_the_token()
    {
        AuthenticationProperties? session = null;
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o => o.Events.OnValidatePrincipal = context =>
            {
                session = context.Properties;
                return Task.CompletedTask;
            })));
        using var client = await ProsperaFixture.PageClientAsync(factory, ProsperaFixture.NewSubject());

        using var response = await client.GetAsync("/", Ct);

        Assert.NotNull(session);
        Assert.Equal(["access_token", "id_token"], session.GetTokens().Select(t => t.Name).Order());
        Assert.InRange(session.ExpiresUtc!.Value, DateTimeOffset.UtcNow.AddMinutes(55), DateTimeOffset.UtcNow.AddMinutes(60));
    }

    internal sealed class ShiftedClock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
    }

    /// <summary>Spoils the session's token on its way to the API.</summary>
    private sealed class BadToken : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
            return base.SendAsync(request, ct);
        }
    }
}
