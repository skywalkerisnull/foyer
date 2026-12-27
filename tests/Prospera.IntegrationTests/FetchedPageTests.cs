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

    [Fact]
    public async Task A_page_fetched_ahead_doesnt_use_up_the_word_that_a_change_was_lost()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        client.DefaultRequestHeaders.Add("Cookie", "prospera.lost-change=1");

        using var ahead = await client.SendAsync(Fetch("/prospera/accounts"), Ct);

        Assert.Equal(HttpStatusCode.OK, ahead.StatusCode);
        Assert.DoesNotContain("that change wasn't saved", WebUtility.HtmlDecode(await ahead.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.False(ahead.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("prospera.lost-change", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("same-origin", true)]
    [InlineData("none", true)]
    [InlineData("same-site", false)]
    [InlineData("cross-site", false)]
    [InlineData(null, false)]
    public async Task A_page_is_compressed_only_when_no_other_site_asked_for_it(string? askedBy, bool compressed)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var request = new HttpRequestMessage(HttpMethod.Get, "/prospera/accounts");
        request.Headers.Add("Accept-Encoding", "gzip, br");
        if (askedBy is not null) request.Headers.Add("Sec-Fetch-Site", askedBy);

        using var answer = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(compressed ? ["br"] : [], answer.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("/css/app.css")]
    [InlineData("/js/htmx.min.js")]
    public async Task Styles_and_scripts_are_compressed(string file)
    {
        using var client = fixture.Factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, file);
        request.Headers.Add("Accept-Encoding", "gzip, br");

        using var answer = await client.SendAsync(request, Ct);

        Assert.Equal(["br"], answer.Content.Headers.ContentEncoding);
    }

    private static HttpRequestMessage Fetch(string page)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, page);
        request.Headers.Add("X-Prospera-Page", "1");
        return request;
    }
}
