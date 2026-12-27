using Microsoft.EntityFrameworkCore;
using System.Text;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>What someone sends never reaches the log, even when it can't be understood.</summary>
[Collection(ProsperaCollection.Name)]
public class LogPrivacyTests(ProsperaFixture fixture)
{
    private const string Sentinel = "sentinel-7391-private";

    [Theory]
    [InlineData("POST", "/prospera/v1/accounts", $$"""{"name":"{{Sentinel}}","kind":"{{Sentinel}}"}""")]
    [InlineData("POST", "/prospera/v1/transactions", $$"""{"amount_cents":"{{Sentinel}}"}""")]
    [InlineData("POST", "/prospera/v1/transactions", $$"""{"description":"{{Sentinel}}","date":{"year":1,"month":1,"day":1} }""")]
    [InlineData("POST", "/prospera/v1/imports", $$"""{"file_name":"{{Sentinel}}","content":"{{Sentinel}}!"}""")]
    [InlineData("POST", "/prospera/v1/people", $$"""{"display_name":"a" {{Sentinel}}""")]
    [InlineData("POST", "/prospera/v1/people", $$"""{"{{Sentinel}}":"a"}""")]
    [InlineData("GET", $"/prospera/v1/transactions?text={Sentinel}&page_token={Sentinel}", null)]
    [InlineData("GET", $"/prospera/v1/transactions?from.year={Sentinel}", null)]
    [InlineData("GET", $"/prospera/v1/net-worth/history?range={Sentinel}", null)]
    [InlineData("GET", $"/prospera/v1/accounts/{Sentinel}", null)]
    [InlineData("GET", $"/{Sentinel}", null)]
    [InlineData("GET", $"/prospera/people?name={Sentinel}", null)]
    public async Task A_request_that_is_refused_is_not_quoted(string method, string url, string? body)
    {
        using var client = await fixture.ApiClientAsync(ProsperaRoles.Member, ProsperaFixture.NewSubject());

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json"),
        }, TestContext.Current.CancellationToken);

        Assert.False(response.IsSuccessStatusCode);
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(Sentinel, StringComparison.Ordinal));
    }

    /// <summary>A failure's message can hold what somebody typed. EF puts it in its own words, and the server in the exception it logs.</summary>
    [Fact]
    public async Task What_a_failure_says_is_not_logged()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.WithDatabaseAsync(db => db.Database.SqlQueryRaw<int>("SELECT CAST('not-a-' || 'number' AS integer) AS \"Value\"").SingleAsync()));
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        using var failed = await client.GetAsync("/_test/fail", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain(ProsperaFactory.FailureSecret, await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains(fixture.Factory.Logs.Lines, l => l.Contains("System.InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains(ProsperaFactory.FailureSecret, StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Factory.Logs.Lines, l => l.Contains("not-a-number", StringComparison.Ordinal));
    }
}
