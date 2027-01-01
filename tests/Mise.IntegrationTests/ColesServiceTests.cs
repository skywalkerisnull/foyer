using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mise.Server.Coles;

namespace Mise.IntegrationTests;

/// <summary>The search's partner name, given on Running Foyer's page (ADR-0019), is what the search goes by.</summary>
[Collection(MiseCollection.Third)]
public class ColesServiceTests(MiseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Api = "/v1/running/services/coles";

    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> host, string role)
    {
        using var signedIn = await fixture.ApiClientAsync(role);
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signedIn.DefaultRequestHeaders.Authorization!.Parameter);
        return client;
    }

    [Fact]
    public async Task Given_on_the_page_it_holds_at_once_and_is_gone_when_removed()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Foyer:RunBy", "test-parent"));
        using var api = await ClientAsync(host, "parent");
        string Partner() => host.Services.GetRequiredService<IOptionsMonitor<ColesOptions>>().CurrentValue.SearchPartner;
        Assert.Equal("", Partner());

        using var child = await ClientAsync(host, "child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync(Api, new { values = new { partner = "someone" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync(Api, new { values = new { partner = "two words" } }, Ct)).StatusCode);
        (await api.PutAsJsonAsync(Api, new { values = new { partner = "made-up-partner" } }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("made-up-partner", Partner());
        Assert.Contains("made-up-partner", await api.GetStringAsync(Api, Ct));

        (await api.DeleteAsync(Api, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("", Partner());
    }

    [Theory]
    [InlineData("source")]
    [InlineData("off")]
    [InlineData("made_up_field")]
    public async Task Only_the_partner_can_be_given(string field)
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Foyer:RunBy", "test-parent"));
        using var api = await ClientAsync(host, "parent");
        var values = new Dictionary<string, string> { ["partner"] = "made-up-partner", [field] = "x" };
        var answer = await api.PutAsJsonAsync(Api, new { values }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains(field, await answer.Content.ReadAsStringAsync(Ct));
        Assert.Equal("", host.Services.GetRequiredService<IOptionsMonitor<ColesOptions>>().CurrentValue.SearchPartner);
    }
}
