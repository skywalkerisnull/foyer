using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>The pages for signing in with Foyer's own accounts, as a browser and its passkey use them.</summary>
public sealed partial class ProviderTests
{
    private const string OnAPhone = "Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1";

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex FormToken();

    private static string TokenIn(string page) => FormToken().Match(page).Groups[1].Value;

    private static async Task<(HttpStatusCode Status, string? To, string Body)> PostAsync(Browser browser, string to, string token, params (string Key, string Value)[] says)
    {
        using var form = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. says.Select(s => KeyValuePair.Create(s.Key, s.Value))]);
        using var got = await browser.Http.PostAsync(to, form, Ct);
        return (got.StatusCode, got.Headers.Location?.OriginalString, await got.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A passkey for this account, made as its own page will have it made.</summary>
    private static async Task<MadeUpAuthenticator> PasskeyOfAsync(Arrangement foyer, Account account)
    {
        var phone = new MadeUpAuthenticator(new Uri(At(foyer)).Host);
        await InAsync(foyer, async s =>
        {
            var (ask, answer) = (new DefaultHttpContext { RequestServices = s }, new DefaultHttpContext { RequestServices = s });
            // Found again in here: one that was only looked at can't be changed.
            account = (await s.GetRequiredService<AccountManager>().FindByIdAsync(account.Id.ToString()))!;
            var asked = await s.GetRequiredService<Passkeys>().AskToMakeAsync(ask, account);
            answer.Request.Headers.Cookie = ask.Response.Headers.SetCookie.ToString().Split(';')[0];
            Assert.True(await s.GetRequiredService<Passkeys>().AddAsync(answer, account, phone.Make(asked, At(foyer)), "Alex's phone", Ct));
            return 0;
        });
        return phone;
    }

    /// <summary>From wherever they wanted to go to where they end up, by the page and their passkey.</summary>
    private static async Task<(string Path, HttpStatusCode Status, string Body)> SignInAsync(Browser browser, MadeUpAuthenticator phone, string to)
    {
        var page = await browser.GoAsync(to);
        Assert.Equal((SignInPages.SignIn, HttpStatusCode.OK), (page.Path, page.Status));
        var asked = await PostAsync(browser, SignInPages.Ask, TokenIn(page.Body));
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        var back = WebUtility.HtmlDecode(Regex.Match(page.Body, "name=\"to\" value=\"([^\"]+)\"").Groups[1].Value);
        var done = await PostAsync(browser, SignInPages.SignIn, TokenIn(page.Body), ("answer", phone.Answer(asked.Body, Public)), ("to", back));
        Assert.Equal(HttpStatusCode.Redirect, done.Status);
        return await browser.GoAsync(done.To!);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_passkey_opens_the_page_they_were_going_to(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var browser = new Browser(foyer);
        browser.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        var first = await browser.GoAsync("/alpha/plan?day=3");
        Assert.Contains("<h1>Sign in to Foyer</h1>", first.Body, StringComparison.Ordinal);
        Assert.Contains("Foyer hasn't been used on this phone yet.", WebUtility.HtmlDecode(first.Body), StringComparison.Ordinal);
        Assert.DoesNotContain("Alex", first.Body, StringComparison.Ordinal);
        Assert.Equal(("/alpha/plan", HttpStatusCode.OK), (await SignInAsync(browser, phone, "/alpha/plan?day=3")) is var (p, s, _) ? (p, s) : default);
        // Open already, in another window.
        Assert.Equal("/", (await browser.GoAsync("/sign-in")).Path);

        // Signed out, this phone knows a first name and nothing else of theirs.
        var token = TokenIn((await browser.GoAsync("/people")).Body);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(browser, "/signout", token)).Status);
        var known = await browser.GoAsync("/");
        Assert.Contains("<h1>Hello, Alex</h1>", known.Body, StringComparison.Ordinal);
        Assert.Contains("Sign in with this phone", known.Body, StringComparison.Ordinal);
        Assert.Equal("/", (await SignInAsync(browser, phone, "/")).Path);
        await PostAsync(browser, "/signout", TokenIn((await browser.GoAsync("/people")).Body));
        // "I'm not Alex" forgets it, for a copy of the cookie too.
        known = await browser.GoAsync("/");
        var word = browser.Jar[KnownDevices.Cookie];
        Assert.Equal((HttpStatusCode.Redirect, "/sign-in?to=%2F"), (await PostAsync(browser, SignInPages.Forget, TokenIn(known.Body))) is var (f, t, _) ? (f, t) : default);
        Assert.DoesNotContain(KnownDevices.Cookie, browser.Jar.Keys);
        browser.Jar[KnownDevices.Cookie] = word;
        Assert.Contains("<h1>Sign in to Foyer</h1>", (await browser.GoAsync("/")).Body, StringComparison.Ordinal);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.devices"));
    }

    [Fact]
    public async Task What_isnt_a_good_answer_signs_nobody_in_and_says_only_that()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var browser = new Browser(foyer);
        var token = TokenIn((await browser.GoAsync("/sign-in")).Body);
        async Task<string> AskedAsync() => (await PostAsync(browser, SignInPages.Ask, token)).Body;
        var used = phone.Answer(await AskedAsync(), Public);
        Assert.Equal("/", (await PostAsync(browser, SignInPages.SignIn, token, ("answer", used))).To);
        await PostAsync(browser, "/signout", TokenIn((await browser.GoAsync("/people")).Body));
        token = TokenIn((await browser.GoAsync("/sign-in")).Body);
        var stranger = new MadeUpAuthenticator("foyer.home.example");
        foreach (var answer in new[]
                 {
                     used, "", "{}", "not json", new string('x', SignInPages.MostAnswer), phone.Answer(await AskedAsync(), "https://evil.example"), phone.Answer(await AskedAsync(), Public, verified: false),
                     phone.Answer(await AskedAsync(), Public, badSignature: true), stranger.Answer(await AskedAsync(), Public),
                 })
            Assert.Equal("/sign-in?wrong=1&to=%2F", (await PostAsync(browser, SignInPages.SignIn, token, ("answer", answer))).To);
        Assert.DoesNotContain(AccountSessions.Cookie, browser.Jar.Keys);
        // From another site's page, with the cookie but no word from a page of Foyer's.
        foreach (var at in new[] { SignInPages.SignIn, SignInPages.Ask, SignInPages.Forget }) Assert.Equal((at, HttpStatusCode.BadRequest), (at, (await PostAsync(browser, at, "")).Status));
        // What's asked says nobody's name, and nothing of who has a passkey.
        var asked = JsonNode.Parse(await AskedAsync())!;
        Assert.Empty(asked["allowCredentials"]?.AsArray() ?? []);
        Assert.Equal("required", (string?)asked["userVerification"]);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/connect/authorize")]
    [InlineData("/signout")]
    [InlineData("/accounts")]
    [InlineData(null)]
    public void Nobody_is_sent_elsewhere_after_signing_in(string? to) => Assert.Equal("/", SignInPages.Back(to));

    /// <summary>Somebody else signs in where the last one only closed the window.</summary>
    [Fact]
    public async Task Whoever_signs_in_has_the_browser_to_themselves()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (alex, sam) = (await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult)), await PasskeyOfAsync(foyer, await AddAsync(foyer, "Sam", MembershipEntity.Adult)));
        var browser = new Browser(foyer);
        await SignInAsync(browser, alex, "/");
        // The account's session ended, as from another device; Foyer's own cookie is still there.
        browser.Jar.TryRemove(AccountSessions.Cookie, out _);
        var page = await browser.GoAsync("/sign-in");
        var asked = (await PostAsync(browser, SignInPages.Ask, TokenIn(page.Body))).Body;
        await PostAsync(browser, SignInPages.SignIn, TokenIn(page.Body), ("answer", sam.Answer(asked, Public)));
        Assert.Contains("Sam: your menu", (await browser.GoAsync("/")).Body, StringComparison.Ordinal);
    }

    /// <summary>A script that got into another page is at the same address as these, so nothing in one of these may be anybody's to put there.</summary>
    private static async Task StrictAsync(Browser browser, string path, string asks)
    {
        using var got = await browser.Http.GetAsync(path, Ct);
        var (body, policy) = (await got.Content.ReadAsStringAsync(Ct), got.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(got.StatusCode == HttpStatusCode.OK, path + ": " + got.StatusCode + " " + got.Headers.Location);
        Assert.Equal($"default-src 'none'; script-src {Public}/_foyer/js/accounts.js; style-src {Public}/_foyer/css/foyer.css {Public}/_foyer/css/accounts.css; img-src {Public}/_foyer/icons/; font-src {Public}/_foyer/fonts/; "
            + $"connect-src {Public}{asks}; form-action 'self'; base-uri 'none'; frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types 'none'", policy);
        Assert.Equal(("DENY", true), (got.Headers.GetValues("X-Frame-Options").Single(), got.Headers.CacheControl!.NoStore));
        // No style or script in the page: each script tag has its address, and there's no style tag, no style= and no on…=.
        Assert.Equal([StrictPages.Script], Regex.Matches(body, "<script([^>]*)>").Select(m => Regex.Match(m.Groups[1].Value, "src=\"([^\"?]+)").Groups[1].Value));
        Assert.Matches("<script[^>]*></script>", body);
        Assert.DoesNotMatch("(?i)<style|<[^>]+\\s(style|on[a-z]+)\\s*=\\s*[\"']|javascript:|<iframe|hx-", body);
        Assert.Equal([StrictPages.ShellSheet, StrictPages.Sheet], Regex.Matches(body, "rel=\"stylesheet\" href=\"([^\"?]+)").Select(m => m.Groups[1].Value));
        // Every other address in it that a browser would fetch by itself is one that the policy lets it.
        Assert.All(Regex.Matches(body, "<img[^>]+src=\"([^\"]+)"), m => Assert.StartsWith("/_foyer/icons/", m.Groups[1].Value, StringComparison.Ordinal));

        using var piece = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "HX-Request", "true" }, { "HX-Boosted", "true" } } };
        using var sent = await browser.Http.SendAsync(piece, Ct);
        Assert.Equal((HttpStatusCode.NoContent, path), (sent.StatusCode, sent.Headers.GetValues("HX-Redirect").Single()));
    }

    [Fact]
    public async Task The_sign_in_pages_let_nothing_in()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        await AddAsync(foyer, "Alex", MembershipEntity.Adult);
        var browser = new Browser(foyer);
        foreach (var path in new[] { "/sign-in", "/sign-in?wrong=1&to=%2Faccount", "/sign-in/other" }) await StrictAsync(browser, path, SignInPages.Ask);
        foreach (var file in new[] { StrictPages.Script, StrictPages.Sheet, StrictPages.ShellSheet }) Assert.Equal((file, HttpStatusCode.OK), (file, (await browser.GoAsync(file)).Status));
        // Somebody's own words in the address stay words.
        Assert.DoesNotContain("<b>", (await browser.GoAsync("/sign-in?to=" + Uri.EscapeDataString("/account/\"><b>"))).Body, StringComparison.Ordinal);
    }

    /// <summary>A whole home may share one address. With none left there, the page still comes, and never goes round and round.</summary>
    [Fact]
    public async Task An_address_with_nothing_left_still_gets_the_page()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public, "--Home:RateSignedOut=60"));
        await AddAsync(foyer, "Alex", MembershipEntity.Adult);
        var browser = new Browser(foyer);
        // From outside: the tests' own address is Foyer's own.
        browser.Http.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.7");
        var (codes, last) = (new List<HttpStatusCode>(), default(HttpStatusCode));
        for (var n = 0; n < 90; n++)
        {
            using var got = await browser.Http.GetAsync("/sign-in", Ct);
            codes.Add(last = got.StatusCode);
        }

        Assert.All(codes, c => Assert.Equal(HttpStatusCode.OK, c));
    }
}
