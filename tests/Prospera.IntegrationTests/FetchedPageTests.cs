using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Prospera.IntegrationTests;

/// <summary>What the server does for pages that js/pages.js swaps in or fetches ahead, and when it compresses a page.</summary>
public class FetchedPageTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_page_fetched_after_the_session_ended_is_told_so_and_not_sent_to_another_site()
    {
        var clock = new SessionTests.ShiftedClock();
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Home:SignedInIdle", "0").ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var username = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(username);
        using var client = await ProsperaFixture.PageClientAsync(factory, username);
        clock.Ahead = TimeSpan.FromMinutes(12 * 60 + 1);

        using var answer = await client.SendAsync(Fetch("/prospera/accounts"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsStringAsync(Ct));
    }

    private static HttpRequestMessage Fetch(string page)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, page);
        foreach (var (name, value) in new[] { ("X-Prospera-Page", "1"), ("HX-Request", "true"), ("HX-Boosted", "true") }) request.Headers.Add(name, value);
        return request;
    }
}
