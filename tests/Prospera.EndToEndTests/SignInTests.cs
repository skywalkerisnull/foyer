using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

[Collection(E2eCollection.Name)]
public class SignInTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task First_sign_in_chooses_a_person_and_opens_the_overview(bool javaScript)
    {
        var username = $"alex-{Guid.NewGuid():N}";
        var page = await fixture.SignInAsync(username, javaScript, choose: false);

        Assert.Equal("Which of these is you?", await page.Locator("h1").InnerTextAsync());
        await page.GetByLabel("I'm new").CheckAsync();
        await page.GetByLabel("Your name, if you're new").FillAsync("Alex " + username);
        await page.ClickAsync("button:text-is('Continue')");
        await page.WaitForURLAsync(fixture.BaseUrl + "/");

        Assert.Equal("Overview", await page.Locator("h1").InnerTextAsync());
        Assert.Equal($"Signed in as Alex {username}", await page.Locator(".nav-foot p").First.InnerTextAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task People_are_added_with_scripts_and_without(bool javaScript)
    {
        var page = await fixture.SignInAsync($"alex-{Guid.NewGuid():N}", javaScript);
        var complaints = new List<string>();
        page.Console += (_, message) => { if (message.Type == "error" && !message.Text.Contains("422", StringComparison.Ordinal)) complaints.Add(message.Text); };
        var name = $"Sam {Guid.NewGuid():N}";
        await page.GotoAsync(fixture.BaseUrl + "/people");

        await page.ClickAsync("summary:has-text('Add person')");
        var form = page.Locator("form[action='/people/add']");
        await form.GetByLabel("Name").FillAsync(new string('x', 101));
        await form.GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(form.Locator(".field-error")).ToBeVisibleAsync();
        await Assertions.Expect(form.Locator(".notice--error")).ToBeFocusedAsync();
        // htmx stays on the page; a plain post goes to the form's address.
        Assert.Equal(fixture.BaseUrl + (javaScript ? "/people" : "/people/add"), page.Url);

        await form.GetByLabel("Name").FillAsync(name);
        await form.GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(page.Locator(".list strong", new() { HasText = name })).ToBeVisibleAsync();

        Assert.Equal(fixture.BaseUrl + "/people", page.Url);
        // Nothing the Content-Security-Policy refuses: no eval, no inline script or style.
        Assert.Empty(complaints);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_form_sent_after_the_session_ended_signs_in_and_says_so(bool javaScript)
    {
        var username = $"alex-{Guid.NewGuid():N}";
        var page = await fixture.SignInAsync(username, javaScript);
        await page.GotoAsync(fixture.BaseUrl + "/people");
        await page.ClickAsync("summary:has-text('Add person')");
        var form = page.Locator("form[action='/people/add']");
        await form.GetByLabel("Name").FillAsync("Too late " + username);
        await page.Context.ClearCookiesAsync(new() { Name = "prospera.auth" });

        await form.GetByRole(AriaRole.Button).ClickAsync();
        await page.FillAsync("input[name=username]", username);
        await page.ClickAsync("input[type=submit]");
        await page.WaitForURLAsync(fixture.BaseUrl + "/people");

        Assert.Equal("You were signed out, so that change wasn't saved.", await page.Locator(".notice").InnerTextAsync());
        Assert.DoesNotContain("Too late " + username, await page.Locator("main").InnerTextAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/people")]
    [InlineData("/no-such-page")]
    public async Task Nothing_scrolls_sideways_on_a_phone(string url)
    {
        var page = await fixture.SignInAsync($"alex-{Guid.NewGuid():N}", width: 390, height: 844);

        await page.GotoAsync(fixture.BaseUrl + url);

        Assert.True(await page.EvaluateAsync<int>("document.documentElement.scrollWidth") <= 390);
    }

    [Fact]
    public async Task Signing_out_ends_at_the_provider()
    {
        var page = await fixture.SignInAsync($"alex-{Guid.NewGuid():N}");

        await page.Locator(".nav-foot button:text-is('Sign out')").ClickAsync();
        await page.WaitForURLAsync(url => !url.StartsWith(fixture.BaseUrl, StringComparison.Ordinal));

        await page.GotoAsync(fixture.BaseUrl + "/people");
        Assert.DoesNotContain(fixture.BaseUrl + "/people", page.Url);
    }
}
