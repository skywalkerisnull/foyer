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

        using var sent = await client.GetAsync("/people?a=1&b=2", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal("/choose?return=%2Fpeople%3Fa%3D1%26b%3D2", sent.Headers.Location!.OriginalString);

        using var chosen = await client.SendFormAsync(sent.Headers.Location.OriginalString, "/choose/link", ("person_id", "new"), ("new_display_name", subject));
        Assert.Equal("/people?a=1&b=2", chosen.Headers.Location!.OriginalString);
        Assert.Contains($"Signed in as {subject}<", await client.ReadPageAsync("/people?a=1&b=2"));

        // It is settled: the question isn't asked again.
        using var again = await client.GetAsync("/choose?return=%2Fpeople", TestContext.Current.CancellationToken);
        Assert.Equal("/people", again.Headers.Location!.OriginalString);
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
        var page = "/choose?return=" + Uri.EscapeDataString(address);

        using var chosen = await client.SendFormAsync(page, "/choose/link", ("person_id", "new"), ("new_display_name", subject));
        using var linked = await client.GetAsync(page, TestContext.Current.CancellationToken);

        Assert.Equal("/", chosen.Headers.Location!.OriginalString);
        Assert.Equal("/", linked.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Choosing_an_existing_person_links_them_and_choosing_nobody_says_so()
    {
        var sam = await AddAsync("sam");
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject(), link: false);

        using var nobody = await client.SendFormAsync("/choose?return=%2Fpeople", "/choose/link", ("new_display_name", "typed"));
        var html = await nobody.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nobody.StatusCode);
        Assert.Contains("Choose who you are.", html);
        Assert.Contains("value=\"typed\"", html);

        using var chosen = await client.SendFormAsync("/choose?return=%2Fpeople", "/choose/link", ("person_id", sam.Id), ("new_display_name", ""));
        Assert.Equal("/people", chosen.Headers.Location!.OriginalString);
        Assert.Contains($"Signed in as {sam.DisplayName}<", await client.ReadPageAsync("/people"));
    }

    [Fact]
    public async Task Adding_a_person_returns_to_the_page_with_its_query()
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var name = ProsperaFixture.NewSubject("<b>Sam</b>");

        using var added = await client.SendFormAsync("/people?a=1", "/people/add", ("display_name", name));

        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal("/people?a=1", added.Headers.Location!.OriginalString);
        var raw = await client.GetStringAsync("/people", TestContext.Current.CancellationToken);
        Assert.Contains($"<strong>{WebUtility.HtmlEncode(name)}</strong>", raw);
        Assert.DoesNotContain("<b>", raw);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_field_error_keeps_what_was_typed_and_opens_the_form(bool htmx)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        if (htmx) client.DefaultRequestHeaders.Add("HX-Request", "true");
        var typed = new string('x', 101);

        using var refused = await client.SendFormAsync("/people", "/people/add", ("display_name", typed));
        var html = await refused.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<details class=\"reveal\" open"));
        Assert.Contains($"value=\"{typed}\"", html);
        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.Contains("href=\"#people-add-display_name\"", html);
        Assert.Contains("id=\"people-add-display_name-err\"", html);
        // Opening the form's address, which the browser now shows, goes to the page.
        using var reopened = await client.GetAsync("/people/add", TestContext.Current.CancellationToken);
        Assert.Equal("/people", reopened.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_rename_from_an_old_page_is_refused_then_works()
    {
        var sam = await AddAsync("sam");
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var action = $"/people/{sam.Id}/rename";
        var old = await client.ReadPageAsync("/people");
        using var first = await client.SendFormAsync("/people", action, ("display_name", sam.DisplayName + "-first"));

        using var stale = await client.SendAsync(Pages.FormRequest(old, action, ("display_name", sam.DisplayName + "-second")), TestContext.Current.CancellationToken);
        var html = await stale.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("This changed since you opened it", html);
        Assert.Contains($"<strong>{sam.DisplayName}-first</strong>", html);
        Assert.Contains($"value=\"{sam.DisplayName}-second\"", html);

        Assert.False(stale.Headers.Contains("HX-Retarget"));

        // With htmx the message, which is outside the form, comes too.
        var viaHtmx = Pages.FormRequest(old, action, ("display_name", sam.DisplayName + "-second"));
        viaHtmx.Headers.Add("HX-Request", "true");
        using var staleHtmx = await client.SendAsync(viaHtmx, TestContext.Current.CancellationToken);
        Assert.Equal("#main", staleHtmx.Headers.GetValues("HX-Retarget").Single());

        // The page shown again holds the version there is now.
        using var retried = await client.SendAsync(Pages.FormRequest(html, action, ("display_name", sam.DisplayName + "-second")), TestContext.Current.CancellationToken);
        Assert.Equal("/people", retried.Headers.Location!.OriginalString);
        Assert.Contains($"<strong>{sam.DisplayName}-second</strong>", await client.ReadPageAsync("/people"));
    }

    [Fact]
    public async Task Deleting_is_offered_without_a_signin_and_says_when_they_are_gone()
    {
        var sam = await AddAsync("sam");
        var subject = ProsperaFixture.NewSubject();
        using var client = await fixture.PageClientAsync(subject);
        var me = await fixture.LinkAsync(subject);
        var page = await client.ReadPageAsync("/people");
        Assert.DoesNotContain($"/people/{me.Id}/delete", page);

        using var deleted = await client.SendAsync(Pages.FormRequest(page, $"/people/{sam.Id}/delete"), TestContext.Current.CancellationToken);
        using var twice = await client.SendAsync(Pages.FormRequest(page, $"/people/{sam.Id}/delete"), TestContext.Current.CancellationToken);

        Assert.Equal("/people", deleted.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        var html = await twice.ReadHtmlAsync();
        Assert.Contains("That is no longer here, so nothing was saved.", html);
        Assert.DoesNotContain(sam.DisplayName, html);
    }

    [Fact]
    public async Task Deleting_someone_who_has_since_signed_in_says_why_not()
    {
        var sam = await AddAsync("sam");
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var page = await client.ReadPageAsync("/people");
        using var samsPages = await fixture.PageClientAsync(ProsperaFixture.NewSubject(), link: false);
        using var linked = await samsPages.SendFormAsync("/choose", "/choose/link", ("person_id", sam.Id));

        using var refused = await client.SendAsync(Pages.FormRequest(page, $"/people/{sam.Id}/delete"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Unlink the sign-in first.", await refused.ReadHtmlAsync());
    }

    [Fact]
    public async Task Unlinking_yourself_asks_who_you_are_again()
    {
        var subject = ProsperaFixture.NewSubject();
        using var client = await fixture.PageClientAsync(subject);
        var me = await fixture.LinkAsync(subject);

        using var unlinked = await client.SendFormAsync("/people", $"/people/{me.Id}/unlink");
        using var next = await client.GetAsync(unlinked.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal("/people", unlinked.Headers.Location!.OriginalString);
        Assert.Equal("/choose?return=%2Fpeople", next.Headers.Location!.OriginalString);
        Assert.Contains(me.Id, await client.ReadPageAsync("/choose"));
    }

    [Theory]
    [InlineData("/people/add")]
    [InlineData("/people/0197a3a5-0000-7000-8000-000000000000/delete")]
    [InlineData("/choose/link")]
    public async Task A_forged_post_is_refused(string action)
    {
        using var client = await fixture.PageClientAsync(ProsperaFixture.NewSubject());

        using var forged = await client.PostAsync(action, new FormUrlEncodedContent([new("display_name", "Forged")]), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    private async Task<Person> AddAsync(string name)
    {
        using var api = await fixture.ApiClientAsync(ProsperaRoles.Member, ProsperaFixture.NewSubject());
        return await api.CallAsync<Person>(HttpMethod.Post, "/v1/people", new CreatePersonRequest { DisplayName = ProsperaFixture.NewSubject(name) });
    }
}
