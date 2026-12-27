using System.Net;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary>What a form in a panel is answered (js/panel.js reads it), and a panel's own address.</summary>
[Collection(ProsperaCollection.Name)]
public class PanelFormTests(ProsperaFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Saved_from_a_panel_it_says_where_to_go_and_what_was_done()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var name = ProsperaFixture.NewSubject("zoë");

        using var saved = await SendAsync(client, "/prospera/people/add?a=1", "/prospera/people/add", ("display_name", name));

        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.Equal("/prospera/people?a=1", saved.Headers.GetValues("X-Prospera-Then").Single());
        Assert.Equal($"Added {name}", Uri.UnescapeDataString(saved.Headers.GetValues("X-Prospera-Said").Single()));
        Assert.Contains($">{name}</strong>", await client.ReadPageAsync("/prospera/people"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refused_it_is_the_panel_again_with_what_was_typed(bool fromPanel)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var typed = new string('x', 101);

        using var refused = fromPanel
            ? await SendAsync(client, "/prospera/people/add", "/prospera/people/add", ("display_name", typed))
            : await client.SendFormAsync("/prospera/people/add", "/prospera/people/add", ("display_name", typed));
        var html = await refused.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.False(refused.Headers.Contains("HX-Retarget"));
        Assert.Contains("<section id=\"panel\" data-kind=\"side\"", html);
        Assert.Contains($"value=\"{typed}\"", html);
        Assert.Contains("href=\"#people-add-display_name\"", html);
    }

    [Fact]
    public async Task A_stale_form_says_so_once_and_holds_the_version_there_is_now()
    {
        var sam = await AddAsync();
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var address = $"/prospera/people/{sam.Id}/rename";
        var old = await client.ReadPageAsync(address);
        using var first = await client.SendFormAsync(address, address, ("display_name", sam.DisplayName + "-first"));

        using var stale = await client.SendAsync(Pages.FormRequest(old, address, ("display_name", sam.DisplayName + "-second")), Ct);
        var html = await stale.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("data-kind=\"modal\"", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "This changed since you opened it"));
        using var again = await client.SendAsync(Pages.FormRequest(html, address, ("display_name", sam.DisplayName + "-second")), Ct);
        Assert.Equal("/prospera/people", again.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task About_something_that_has_gone_the_page_behind_comes_back()
    {
        var sam = await AddAsync();
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var address = $"/prospera/people/{sam.Id}/delete";
        var old = await client.ReadPageAsync(address);
        using var deleted = await client.SendAsync(Pages.FormRequest(old, address), Ct);
        using var twice = await client.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), address), Ct);

        Assert.Equal("/prospera/people", deleted.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Contains("<h1>People</h1>", await twice.ReadHtmlAsync());
        using var gone = await client.GetAsync(address, Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task By_its_address_it_is_a_page_that_leads_back_with_its_query()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        var html = await client.ReadPageAsync("/prospera/people/add?a=1");

        Assert.Contains("<section id=\"panel\"", html);
        Assert.Contains("href=\"/prospera/people?a=1\" data-panel-close", html);
        Assert.Contains("action=\"/prospera/people/add?a=1\"", html);
        Assert.Contains("href=\"/prospera/people/add?a=1\" class=\"btn btn--primary\" data-panel", await client.ReadPageAsync("/prospera/people?a=1"));
    }

    [Theory]
    [InlineData("/prospera/people/add", "side")]
    [InlineData("/prospera/people/0197a3a5-0000-7000-8000-000000000000/rename", "modal")]
    [InlineData("/prospera/attention", "side")]
    [InlineData("/prospera/people", null)]
    [InlineData("/nowhere", null)]
    public void A_link_knows_what_opens_over_its_page(string address, string? kind) => Assert.Equal(kind, AppPages.PanelAt(address)?.Kind);

    [Fact]
    public async Task The_bell_counts_what_the_list_shows()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        using var home = await Household.CreateAsync(fixture);
        await home.SpendAsync(await home.AddAsync(), Household.Day(2026, 1, 2), -100, "Not sorted");

        var list = await client.ReadPageAsync("/prospera/attention");
        var count = Pages.Words(await client.ReadPageAsync("/prospera/attention/count")).Trim(' ', ',');

        Assert.Contains("no category", list);
        Assert.Equal(count, System.Text.RegularExpressions.Regex.Count(list[list.IndexOf("id=\"panel\"", StringComparison.Ordinal)..list.IndexOf("Further ahead", StringComparison.Ordinal)], "class=\"row-main\"").ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string page, string action, params (string Name, string Value)[] fields)
    {
        var request = Pages.FormRequest(await client.ReadPageAsync(page), action, fields);
        request.Headers.Add("HX-Request", "true");
        request.Headers.Add("X-Prospera-Panel", "1");
        return await client.SendAsync(request, Ct);
    }

    private async Task<Person> AddAsync()
    {
        using var api = await fixture.ApiClientAsync(ProsperaRoles.Member, ProsperaFixture.NewSubject());
        return await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = ProsperaFixture.NewSubject("sam") });
    }
}
