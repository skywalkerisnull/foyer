using Foyer.Tests;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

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
        await page.WaitForURLAsync(fixture.BaseUrl + E2eHost.Overview);

        // The heading goes on with a figure once any test that shares this household has added an account.
        Assert.Matches(@"^Home(\.|$)", await page.Locator("h1").InnerTextAsync());
        await page.GotoAsync(fixture.BaseUrl + "/prospera/profile");
        await Assertions.Expect(page.Locator("#main")).ToContainTextAsync($"Alex {username}");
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
        await page.GotoAsync(fixture.BaseUrl + "/prospera/people");

        await page.OpenPanelAsync("Add person", javaScript);
        var form = page.Locator("form[action='/prospera/people/add']");
        await form.GetByLabel("Name").FillAsync(new string('x', 101));
        await form.GetByRole(AriaRole.Button, new() { Name = "Add person" }).ClickAsync();
        await Assertions.Expect(form.Locator(".field-error")).ToBeVisibleAsync();
        await Assertions.Expect(form.Locator(".notice--error")).ToBeFocusedAsync();
        Assert.Equal(fixture.BaseUrl + "/prospera/people/add", page.Url);
        Assert.Equal(javaScript, await page.EvaluateAsync<bool>("document.getElementById('over').open"));

        await form.GetByLabel("Name").FillAsync(name);
        await form.GetByRole(AriaRole.Button, new() { Name = "Add person" }).ClickAsync();
        await Assertions.Expect(page.Locator(".rows strong", new() { HasText = name })).ToBeVisibleAsync();

        Assert.Equal(fixture.BaseUrl + "/prospera/people", page.Url);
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
        await page.GotoAsync(fixture.BaseUrl + "/prospera/people");
        await page.OpenPanelAsync("Add person", javaScript);
        var form = page.Locator("form[action='/prospera/people/add']");
        await form.GetByLabel("Name").FillAsync("Too late " + username);
        await page.Context.ClearCookiesAsync(new() { Name = "__Host-foyer.session" });

        await form.GetByRole(AriaRole.Button, new() { Name = "Add person" }).ClickAsync();
        await page.FillAsync("input[name=username]", username);
        await page.ClickAsync("input[type=submit]");
        await Assertions.Expect(page.Locator(".bars .notice[role=alert]")).ToHaveTextAsync("You'd been signed out, so your last change wasn't saved. Please make it again.");
        await page.GotoAsync(fixture.BaseUrl + "/prospera/people");
        await Assertions.Expect(page.Locator(".bars .notice[role=alert]")).ToHaveCountAsync(0);
        Assert.DoesNotContain("Too late " + username, await page.Locator("#main").InnerTextAsync());
    }

    [Fact]
    public async Task Signing_out_ends_at_the_provider()
    {
        var page = await fixture.SignInAsync($"alex-{Guid.NewGuid():N}");

        await page.ClickAsync("#me > summary");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await page.WaitForURLAsync(url => !url.StartsWith(fixture.BaseUrl, StringComparison.Ordinal));

        await page.GotoAsync(fixture.BaseUrl + "/prospera/people");
        Assert.DoesNotContain(fixture.BaseUrl + "/prospera/people", page.Url);
    }

    /// <summary>The shell leaves these where they are: Prospera's form has a list of what's wrong at its top, a link to each, with the focus.</summary>
    [Fact]
    public async Task A_refused_form_goes_to_the_list_of_whats_wrong()
    {
        var page = await fixture.SignInAsync($"alex-{Guid.NewGuid():N}", width: Landing.Width, height: Landing.Height);
        await page.GotoAsync(fixture.BaseUrl + "/prospera/people/add");
        var form = page.Locator("form[action='/prospera/people/add']");
        await form.GetByLabel("Name").FillAsync(new string('x', 101));
        await form.GetByRole(AriaRole.Button, new() { Name = "Add person" }).ClickAsync();
        await Assertions.Expect(form.Locator(".field-error")).ToBeVisibleAsync();
        await page.LandsOnAsync("form[action='/prospera/people/add'] .notice--error");
    }
}
