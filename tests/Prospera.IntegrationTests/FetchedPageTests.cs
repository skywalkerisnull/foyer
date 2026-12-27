using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Prospera.IntegrationTests;

/// <summary>What the server does for pages that js/pages.js swaps in or fetches ahead, and when it compresses a page.</summary>
[Collection(ProsperaCollection.Name)]
public class FetchedPageTests(ProsperaFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_page_fetched_after_the_session_ended_starts_no_sign_in_and_loses_no_change()
    {
        var clock = new SessionTests.ShiftedClock();
        await using var factory = fixture.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var username = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(username);
        using var client = await ProsperaFixture.PageClientAsync(factory, username);
        clock.Ahead = TimeSpan.FromMinutes(61);

        using var answer = await client.SendAsync(Fetch("/prospera/accounts"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        Assert.False(answer.Headers.Contains("Set-Cookie"));
        Assert.Empty(await answer.Content.ReadAsStringAsync(Ct));
    }

    private static HttpRequestMessage Fetch(string page)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, page);
        request.Headers.Add("X-Prospera-Page", "1");
        return request;
    }
}
