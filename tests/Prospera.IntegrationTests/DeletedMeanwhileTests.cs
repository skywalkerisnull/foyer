using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Someone is deleted, and their budget with them, after a page read which budgets there are and before it asks for theirs.</summary>
public sealed class DeletedMeanwhileTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    [Theory]
    [InlineData("/prospera/whatif/new?start=car")]
    [InlineData("/prospera/goals")]
    [InlineData("/prospera/goals/add")]
    [InlineData("/prospera/week/settings")]
    [InlineData("/prospera/week/settings/accounts/{account}")]
    [InlineData("/prospera/settle/start?from=2026-12-01")]
    public async Task A_page_about_every_budget_does_without_one_that_has_just_gone(string address)
    {
        var ct = TestContext.Current.CancellationToken;
        var meanwhile = new Meanwhile();
        await using var own = fixture.OnNewDatabase(new DateOnly(2026, 12, 28));
        await using var host = own.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddHttpClient<ProsperaApiClient>().AddHttpMessageHandler(() => new Between(meanwhile))));
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, own, subject);
        var api = new ProsperaApiClient(home.Client);
        var account = await home.AddAsync(home.NewJointAccount(opening: 100_000));
        await home.SpendAsync(account, Day(2026, 12, 15), -10_000);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);

        var kit = await api.CreatePersonAsync(new() { DisplayName = "Kit" }, ct);
        var budget = (await api.ListBudgetsAsync(ct)).Single(b => b.PersonId == kit.Id);
        meanwhile.Before = $"/v1/budgets/{budget.Id}/envelopes";
        meanwhile.Do = () => api.DeletePersonAsync(kit.Id, ct);

        using var page = await browser.GetAsync(address.Replace("{account}", account.Id, StringComparison.Ordinal), ct);

        Assert.Null(meanwhile.Do); // it did ask, and Kit was gone by then
        Assert.DoesNotContain(await api.ListPeopleAsync(ct), p => p.Id == kit.Id);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("There's nothing here", WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(ct)), StringComparison.Ordinal);
    }

    private sealed class Meanwhile
    {
        public string Before { get; set; } = "";
        public Func<Task>? Do { get; set; }
    }

    /// <summary>Between the pages and the API: does something once, just before a certain address is asked for.</summary>
    private sealed class Between(Meanwhile meanwhile) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (meanwhile.Do is { } act && request.RequestUri!.AbsolutePath.EndsWith(meanwhile.Before, StringComparison.Ordinal))
            {
                meanwhile.Do = null;
                await act();
            }

            return await base.SendAsync(request, ct);
        }
    }
}
