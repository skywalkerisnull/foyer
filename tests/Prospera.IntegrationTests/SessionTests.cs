using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary>What happens when a browser session ends. They end here with the provider's token: how they are kept beyond it is Foyer's (ADR-0020).</summary>
public class SessionTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Expired_token_on_a_page_get_signs_in_again_and_returns()
    {
        var clock = new ShiftedClock();
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Home:SignedInIdle", "0").ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var username = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(username);
        using var client = await ProsperaFixture.PageClientAsync(factory, username);

        // The mock provider's tokens last 12 hours.
        clock.Ahead = TimeSpan.FromMinutes(12 * 60 - 1);
        using var during = await client.GetAsync("/prospera/overview?month=2026-11", Ct);
        clock.Ahead = TimeSpan.FromMinutes(12 * 60 + 1);
        using var after = await client.GetAsync("/prospera/overview?month=2026-11", Ct);

        Assert.Equal(HttpStatusCode.OK, during.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.StartsWith(fixture.Issuer, after.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);

        clock.Ahead = TimeSpan.Zero; // the provider's own clock never moved
        using var signedIn = await ProsperaFixture.CompleteSignInAsync(client, after, username);
        Assert.Equal("/prospera/overview?month=2026-11", signedIn.Headers.Location!.OriginalString);
        using var back = await client.GetAsync(signedIn.Headers.Location, Ct);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_after_expiry_saves_nothing(bool htmx)
    {
        var clock = new ShiftedClock();
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Home:SignedInIdle", "0").ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var username = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(username);
        using var client = await ProsperaFixture.PageClientAsync(factory, username);
        var page = await client.ReadPageAsync("/prospera/people/add?from=here");
        var tooLate = ProsperaFixture.NewSubject("too-late");

        clock.Ahead = TimeSpan.FromMinutes(12 * 60 + 1);
        var post = Pages.FormRequest(page, "/prospera/people/add", ("display_name", tooLate));
        post.Headers.Referrer = new Uri("http://localhost/prospera/people?from=here");
        if (htmx) post.Headers.Add("HX-Request", "true");
        var answer = await client.SendAsync(post, Ct);
        if (htmx)
        {
            Assert.Equal("/prospera/people?from=here&unsaved=1", answer.Headers.GetValues("HX-Redirect").Single());
            answer = await client.GetAsync("/prospera/people?from=here&unsaved=1", Ct);
        }

        clock.Ahead = TimeSpan.Zero;
        using var signedIn = await ProsperaFixture.CompleteSignInAsync(client, answer, username);
        Assert.Equal("/prospera/people?from=here&unsaved=1", signedIn.Headers.Location!.OriginalString);
        var back = await client.ReadPageAsync("/prospera/people?from=here&unsaved=1");

        Assert.DoesNotContain(tooLate, back);
        // Foyer says it, once: nothing on the page leads back to it being said.
        Assert.Contains("your last change wasn't saved", System.Net.WebUtility.HtmlDecode(back));
        Assert.DoesNotContain("unsaved", back[back.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains("/prospera/people/add?from=here\"", back);
        answer.Dispose();
    }

    [Fact]
    public async Task A_token_the_api_rejects_signs_in_again()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient<ProsperaApiClient>().AddHttpMessageHandler(() => new BadToken())));
        using var client = await ProsperaFixture.PageClientAsync(factory, ProsperaFixture.NewSubject());

        using var response = await client.GetAsync("/prospera/overview?month=2026-11", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(fixture.Issuer, response.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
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
