using System.Net;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>Choosing who you are, and the People page's forms.</summary>
[Collection(ProsperaCollection.Name)]
public class PeoplePageTests(ProsperaFixture fixture)
{
    [Fact]
    public async Task Unlinked_signin_is_sent_to_choose()
    {
        var subject = ProsperaFixture.NewSubject();
        using var client = await fixture.PageClientAsync(subject, link: false);

        using var sent = await client.GetAsync("/prospera/people?a=1&b=2", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal("/prospera/choose?return=%2Fprospera%2Fpeople%3Fa%3D1%26b%3D2", sent.Headers.Location!.OriginalString);

        using var chosen = await client.SendFormAsync(sent.Headers.Location.OriginalString, "/prospera/choose/link", ("person_id", "new"), ("new_display_name", subject));
        Assert.Equal("/prospera/people?a=1&b=2", chosen.Headers.Location!.OriginalString);
        Assert.Contains($">{subject}<", await client.ReadPageAsync("/prospera/profile"));

        // It is settled: the question isn't asked again.
        using var again = await client.GetAsync("/prospera/choose?return=%2Fprospera%2Fpeople", TestContext.Current.CancellationToken);
        Assert.Equal("/prospera/people", again.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("/\t/evil.example/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public async Task Choosing_never_leads_off_the_site(string address)
    {
        var subject = ProsperaFixture.NewSubject();
        using var client = await fixture.PageClientAsync(subject, link: false);
        var page = "/prospera/choose?return=" + Uri.EscapeDataString(address);

        using var chosen = await client.SendFormAsync(page, "/prospera/choose/link", ("person_id", "new"), ("new_display_name", subject));
        using var linked = await client.GetAsync(page, TestContext.Current.CancellationToken);

        Assert.Equal("/prospera/overview", chosen.Headers.Location!.OriginalString);
        Assert.Equal("/prospera/overview", linked.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Choosing_an_existing_person_links_them_and_choosing_nobody_says_so()
    {
        var sam = await AddAsync("sam");
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject(), link: false);

        using var nobody = await client.SendFormAsync("/prospera/choose?return=%2Fprospera%2Fpeople", "/prospera/choose/link", ("new_display_name", "typed"));
        var html = await nobody.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nobody.StatusCode);
        Assert.Contains("Choose who you are.", html);
        Assert.Contains("value=\"typed\"", html);

        using var chosen = await client.SendFormAsync("/prospera/choose?return=%2Fprospera%2Fpeople", "/prospera/choose/link", ("person_id", sam.Id), ("new_display_name", ""));
        Assert.Equal("/prospera/people", chosen.Headers.Location!.OriginalString);
        Assert.Contains($">{sam.DisplayName}<", await client.ReadPageAsync("/prospera/profile"));
    }

    [Fact]
    public async Task Adding_a_person_returns_to_the_page_with_its_query()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var name = ProsperaFixture.NewSubject("<b>Sam</b>");

        using var added = await client.SendFormAsync("/prospera/people?a=1", "/prospera/people/add", ("display_name", name));

        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal("/prospera/people?a=1", added.Headers.Location!.OriginalString);
        var raw = await client.GetStringAsync("/prospera/people", TestContext.Current.CancellationToken);
        Assert.Contains($">{WebUtility.HtmlEncode(name)}</strong>", raw);
        Assert.DoesNotContain("<b>", raw);
    }

    [Fact]
    public async Task A_field_error_keeps_what_was_typed_and_opens_the_form()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var typed = new string('x', 101);

        using var refused = await client.SendFormAsync("/prospera/people", "/prospera/people/add", ("display_name", typed));
        var html = await refused.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains($"value=\"{typed}\"", html);
        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.Contains("href=\"#people-add-display_name\"", html);
        Assert.Contains("id=\"people-add-display_name-err\"", html);
        // Opening the form's address, which the browser now shows, opens the form afresh.
        Assert.DoesNotContain(typed, await client.ReadPageAsync("/prospera/people/add"));
    }

    private static string Inside(string html) => html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];

    [Fact]
    public async Task Deleting_is_offered_without_a_signin_and_unlinking_with_one()
    {
        var sam = await AddAsync("sam");
        var subject = ProsperaFixture.NewSubject();
        using var client = await fixture.PageClientAsync(subject);
        var me = await fixture.LinkAsync(subject);
        var page = await client.ReadPageAsync("/prospera/people");

        Assert.DoesNotContain($"/prospera/people/{me.Id}/delete", page);
        Assert.Contains($"href=\"/prospera/people/{me.Id}/unlink\"", page);
        // Nor is anyone else's.
        var other = await fixture.LinkAsync(ProsperaFixture.NewSubject("other"));
        Assert.DoesNotContain($"/prospera/people/{other.Id}/unlink", await client.ReadPageAsync("/prospera/people"));
        Assert.DoesNotContain("<form", Inside(await client.ReadPageAsync($"/prospera/people/{other.Id}/unlink")));
        Assert.Contains($"href=\"/prospera/people/{sam.Id}/delete\"", page);
        using var deleted = await client.SendFormAsync("/prospera/people", $"/prospera/people/{sam.Id}/delete");
        Assert.DoesNotContain(sam.DisplayName, await client.ReadPageAsync("/prospera/people"));
    }

    [Fact]
    public async Task Deleting_someone_who_has_since_signed_in_says_why_not()
    {
        var sam = await AddAsync("sam");
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var page = await client.ReadPageAsync($"/prospera/people/{sam.Id}/delete");
        using var samsPages = await fixture.PageClientAsync(ProsperaFixture.NewSubject(), link: false);
        using var linked = await samsPages.SendFormAsync("/prospera/choose", "/prospera/choose/link", ("person_id", sam.Id));

        using var refused = await client.SendAsync(Pages.FormRequest(page, $"/prospera/people/{sam.Id}/delete"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("They have to unlink their sign-in first.", await refused.ReadHtmlAsync());
    }

    [Fact]
    public async Task Unlinking_yourself_asks_who_you_are_again()
    {
        var subject = ProsperaFixture.NewSubject();
        using var client = await fixture.PageClientAsync(subject);
        var me = await fixture.LinkAsync(subject);

        using var unlinked = await client.SendFormAsync("/prospera/people", $"/prospera/people/{me.Id}/unlink");
        using var next = await client.GetAsync(unlinked.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal("/prospera/people", unlinked.Headers.Location!.OriginalString);
        Assert.Equal("/prospera/choose?return=%2Fprospera%2Fpeople", next.Headers.Location!.OriginalString);
        Assert.Contains(me.Id, await client.ReadPageAsync("/prospera/choose"));
    }

    [Theory]
    [InlineData("/prospera/people/add")]
    [InlineData("/prospera/people/0197a3a5-0000-7000-8000-000000000000/delete")]
    [InlineData("/prospera/choose/link")]
    public async Task A_forged_post_is_refused(string action)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var forged = await client.PostAsync(action, new FormUrlEncodedContent([new("display_name", "Forged")]), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    private async Task<Person> AddAsync(string name)
    {
        using var api = await fixture.ApiClientAsync(ProsperaRoles.Member, ProsperaFixture.NewSubject());
        return await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = ProsperaFixture.NewSubject(name) });
    }
}
