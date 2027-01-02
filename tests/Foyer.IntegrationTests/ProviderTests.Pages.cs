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
            await using var transaction = await s.GetRequiredService<AccountsDbContext>().Database.BeginTransactionAsync(Ct);
            Assert.NotNull(await s.GetRequiredService<Passkeys>().AddAsync(answer, account, phone.Make(asked, At(foyer)), "Alex's phone", Ct));
            await transaction.CommitAsync(Ct);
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
        Assert.Equal($"default-src 'none'; script-src {Public}/_foyer/strict/js/accounts.js; style-src {Public}/_foyer/strict/css/foyer.css {Public}/_foyer/strict/css/accounts.css; img-src {Public}/_foyer/strict/icons/; font-src {Public}/_foyer/strict/fonts/; "
            + $"connect-src {Public}{asks}; form-action 'self'; base-uri 'none'; frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types 'none'", policy);
        Assert.Equal(("DENY", true), (got.Headers.GetValues("X-Frame-Options").Single(), got.Headers.CacheControl!.NoStore));
        Assert.Equal(("same-origin", false), (got.Headers.GetValues("Cross-Origin-Opener-Policy").Single(), got.Headers.Contains("Permissions-Policy")));
        // No style or script in the page: each script tag has its address, and there's no style tag, no style= and no on…=.
        Assert.Equal([StrictPages.Script], Regex.Matches(body, "<script([^>]*)>").Select(m => Regex.Match(m.Groups[1].Value, "src=\"([^\"?]+)").Groups[1].Value));
        Assert.Matches("<script[^>]*></script>", body);
        Assert.DoesNotMatch("(?i)<style|<[^>]+\\s(style|on[a-z]+)\\s*=\\s*[\"']|javascript:|<iframe|<[^>]+\\shx-", body);
        Assert.Equal([StrictPages.ShellSheet, StrictPages.Sheet], Regex.Matches(body, "rel=\"stylesheet\" href=\"([^\"?]+)").Select(m => m.Groups[1].Value));
        // Every other address in it that a browser would fetch by itself is one that the policy lets it.
        Assert.All(Regex.Matches(body, "<img[^>]+src=\"([^\"]+)"), m => Assert.StartsWith("/_foyer/strict/icons/", m.Groups[1].Value, StringComparison.Ordinal));
        await KeptByNobodyAsync(browser, path, body);

        using var piece = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "HX-Request", "true" }, { "HX-Boosted", "true" } } };
        using var sent = await browser.Http.SendAsync(piece, Ct);
        Assert.Equal((HttpStatusCode.NoContent, path), (sent.StatusCode, sent.Headers.GetValues("HX-Redirect").Single()));
    }

    /// <summary>What the service worker keeps, any page's script may change. So it leaves the page and every file of it alone, and the browser is told what's in each that could do something.</summary>
    private static async Task KeptByNobodyAsync(Browser browser, string path, string body)
    {
        var worker = Regex.Match((await browser.GoAsync("/sw.js")).Body, @"if \(/(.+)/\.test\(url\.pathname\)\) return;").Groups[1].Value.Replace("\\/", "/", StringComparison.Ordinal);
        Assert.NotEmpty(worker);
        Assert.Matches(worker, path.Split('?')[0]);
        var files = Regex.Matches(body, "<(?:script|link|img|source|image|use)\\b[^>]*?\\s(?:src|href)=\"([^\"#]+)\"[^>]*>");
        Assert.True(files.Count > 4);
        foreach (Match file in files)
        {
            var at = WebUtility.HtmlDecode(file.Groups[1].Value);
            Assert.Matches(worker, at.Split('?')[0]);
            var isPicture = !file.Value.StartsWith("<script", StringComparison.Ordinal) && !file.Value.Contains("stylesheet", StringComparison.Ordinal);
            var what = await browser.Http.GetByteArrayAsync(at, Ct);
            if (!isPicture) Assert.Contains($" integrity=\"sha384-{Convert.ToBase64String(System.Security.Cryptography.SHA384.HashData(what))}\"", WebUtility.HtmlDecode(file.Value), StringComparison.Ordinal);
            // What a sheet asks for itself is beside it.
            if (at.Contains(".css", StringComparison.Ordinal)) Assert.All(Regex.Matches(System.Text.Encoding.UTF8.GetString(what), "url\\(\"?([^)\"]+)"), m => Assert.StartsWith("../fonts/", m.Groups[1].Value, StringComparison.Ordinal));
        }
    }

    /// <summary>No other file of Foyer's can be made the worker for some of its addresses, whoever put it there.</summary>
    [Fact]
    public async Task Only_Foyers_own_worker_is_given_as_one()
    {
        await using var foyer = await Arrangement.StartAsync(services, true, null, Own(Public));
        var browser = new Browser(foyer);
        async Task<HttpStatusCode> AsWorkerAsync(string path)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "Service-Worker", "script" } } };
            return (await browser.Http.SendAsync(ask, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await AsWorkerAsync("/sw.js"));
        foreach (var path in new[] { "/_foyer/js/foyer.js", "/_foyer/strict/js/accounts.js", "/account/x.js", "/alpha/_assets/alpha.js", "/v1/people" }) Assert.Equal((path, HttpStatusCode.Forbidden), (path, await AsWorkerAsync(path)));
    }

    /// <summary>A site beside this one can write the old names of the cookies. With Foyer's own accounts nobody ever had one by them.</summary>
    [Fact]
    public async Task A_session_by_its_old_name_is_nobodys()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var thief = new Browser(foyer);
        await SignInAsync(thief, await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult)), "/");
        var victim = new Browser(foyer);
        foreach (var (name, value) in thief.Jar.Where(c => c.Key.StartsWith("__Host-foyer.session", StringComparison.Ordinal))) victim.Jar[name["__Host-".Length..]] = value;
        Assert.NotEmpty(victim.Jar);
        Assert.Equal(SignInPages.SignIn, (await victim.GoAsync("/")).Path);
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
        for (var n = 0; n < 150; n++)
        {
            using var got = await browser.Http.GetAsync("/sign-in", Ct);
            codes.Add(last = got.StatusCode);
        }

        Assert.All(codes, c => Assert.Equal(HttpStatusCode.OK, c));
    }

    private static Task<string> CodeAsync(Arrangement foyer, TimeSpan? lasts = null) => InAsync(foyer, s => s.GetRequiredService<OneTimeCodes>().MakeAsync(OneTimeCodes.First, lasts ?? OneTimeCodes.FirstLasts, Ct));

    /// <summary>As far as the page where the passkey is made.</summary>
    private static async Task<(Browser Browser, string Token)> AlmostFirstAsync(Arrangement foyer, string code, string name)
    {
        var browser = new Browser(foyer);
        browser.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        var page = await browser.GoAsync("/");
        Assert.Equal((FirstPages.Code, HttpStatusCode.OK), (page.Path, page.Status));
        Assert.Equal(FirstPages.Name, (await PostAsync(browser, FirstPages.Code, TokenIn(page.Body), ("code", code))).To);
        page = await browser.GoAsync(FirstPages.Name);
        Assert.Equal(FirstPages.Passkey, (await PostAsync(browser, FirstPages.Name, TokenIn(page.Body), ("name", name))).To);
        page = await browser.GoAsync(FirstPages.Passkey);
        Assert.Contains("Make my passkey", page.Body, StringComparison.Ordinal);
        return (browser, TokenIn(page.Body));
    }

    private static async Task<(string? To, MadeUpAuthenticator Phone)> MakeFirstAsync(Browser browser, string token)
    {
        var (phone, asked) = (new MadeUpAuthenticator("foyer.home.example"), await PostAsync(browser, FirstPages.Ask, token));
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        return ((await PostAsync(browser, FirstPages.Passkey, token, ("answer", phone.Make(asked.Body, Public)))).To, phone);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_new_home_begins_with_the_servers_code_and_no_other_provider(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var code = await CodeAsync(foyer);
        // As it's typed on a phone.
        var (browser, token) = await AlmostFirstAsync(foyer, code.ToUpperInvariant().Replace('-', ' '), " Zoë ");
        // Nothing is saved until the passkey is there.
        Assert.Equal((0L, 0L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people")));
        var (to, phone) = await MakeFirstAsync(browser, token);
        Assert.Equal("/", to);
        await WriteDownAsync(browser, "/");
        async Task<(string, HttpStatusCode)> At(string page) { var (p, s, _) = await browser.GoAsync(page); return (p, s); }
        foreach (var page in new[] { "/", "/people/new", "/alpha/plan", "/beta/week" }) Assert.Equal((page, HttpStatusCode.OK), await At(page));
        Assert.Equal("1 1 true", await KindsAsync(foyer, "Zoë"));
        // And runs Foyer, by the mark alone: no file names them.
        Assert.Equal(("/running", HttpStatusCode.OK), await At("/running"));
        Assert.Equal("Zoë zoe iPhone false", await AskAsync<string>(foyer.Database, "SELECT a.name || ' ' || a.username || ' ' || p.name || ' ' || s.unconfirmed FROM accounts.accounts a JOIN accounts.passkeys p ON p.account_id = a.id JOIN home.sign_ins s ON s.subject = a.subject AND s.issuer = 'https://foyer.home.example/'"));
        // The passkey opens it the next time, and nothing is left of the first pages.
        await PostAsync(browser, "/signout", TokenIn((await browser.GoAsync("/people")).Body));
        Assert.Equal("/", (await SignInAsync(browser, phone, "/")).Path);
        var late = new Browser(foyer);
        foreach (var page in new[] { FirstPages.Code, FirstPages.Name, FirstPages.Passkey }) Assert.Equal(SignInPages.SignIn, (await late.GoAsync(page)).Path);
        token = TokenIn((await late.GoAsync(SignInPages.SignIn)).Body);
        foreach (var page in new[] { FirstPages.Code, FirstPages.Name, FirstPages.Ask, FirstPages.Passkey }) Assert.Equal((page, SignInPages.SignIn), (page, (await PostAsync(late, page, token, ("code", code), ("name", "Sam"), ("answer", "{}"))).To));
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"));
    }

    /// <summary>Who runs Foyer is given and taken at the server alone, and there's always somebody.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Who_runs_Foyer_is_said_at_the_server(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var (alex, sam, robin) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"), await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"), await AddAsync(foyer, "Robin", MembershipEntity.Child, "robin"));
        await RunAsync(foyer.Database, "UPDATE accounts.accounts SET runs_foyer = true WHERE username = 'alex'");
        var browsers = new Dictionary<string, Browser>();
        foreach (var who in new[] { alex, sam, robin }) browsers[who.Name] = await BrowserOfAsync(foyer, who);
        async Task<string> RunningAsync()
        {
            // As long as it's used again, and a little.
            await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
            var may = new List<string>();
            foreach (var (name, browser) in browsers)
            {
                var (page, settings) = (await browser.GoAsync("/running"), await browser.GoAsync("/settings"));
                Assert.Equal(page is ("/running", HttpStatusCode.OK, _), settings.Body.Contains("href=\"/running", StringComparison.Ordinal));
                if (page is ("/running", HttpStatusCode.OK, _)) may.Add(name);
            }

            return string.Join(", ", may);
        }

        async Task<(int, string)> SayAsync(string username, bool runs)
        {
            using var said = new StringWriter();
            return (await InAsync(foyer, s => FoyerCommand.RunsAsync(s, username, runs, said, Ct)), said.ToString());
        }

        Assert.Equal("Alex", await RunningAsync());
        Assert.True(await SayAsync("alex", false) is (1, var last) && last.Contains("last one", StringComparison.Ordinal));
        Assert.True(await SayAsync("nobody", true) is (1, var none) && none.Contains("Nobody has that username", StringComparison.Ordinal));
        Assert.Equal(0, (await SayAsync(" Sam ", true)).Item1);
        // A child stays one, marked or not.
        Assert.Equal(0, (await SayAsync("robin", true)).Item1);
        Assert.Equal("Alex, Sam", await RunningAsync());
        Assert.Equal(0, (await SayAsync("alex", false)).Item1);
        Assert.Equal("Sam", await RunningAsync());
        using var listed = new StringWriter();
        Assert.Equal(0, await InAsync(foyer, s => FoyerCommand.RunnersAsync(s, listed, Ct)));
        Assert.Equal(["robin  Robin", "sam  Sam"], listed.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        // Of the last two, taken at once, one stays.
        await Task.WhenAll(SayAsync("sam", false), SayAsync("robin", false));
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts WHERE runs_foyer"));
    }

    /// <summary>Two who each got as far as the last page, with a code each had when it was good.</summary>
    [Fact]
    public async Task Theres_one_first_person_however_many_get_to_the_last_page()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var code = await CodeAsync(foyer);
        var all = new List<(Browser Browser, string Token)>();
        foreach (var name in new[] { "Alex", "Sam", "Jo", "Robin" }) all.Add(await AlmostFirstAsync(foyer, code, name));
        var done = await Task.WhenAll(all.Select(a => MakeFirstAsync(a.Browser, a.Token)));
        Assert.Equal(1, done.Count(d => d.To == "/"));
        Assert.Equal((1L, 1L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people")));
    }

    [Fact]
    public async Task The_first_code_is_asked_about_again_when_its_used()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = new Browser(foyer);
        var token = TokenIn((await browser.GoAsync("/")).Body);
        foreach (var wrong in new[] { "", "0000-0000-0000-0000", "x" }) Assert.Equal("/welcome?wrong=1", (await PostAsync(browser, FirstPages.Code, token, ("code", wrong))).To);
        // Nobody gets further by going there.
        foreach (var page in new[] { FirstPages.Name, FirstPages.Passkey }) Assert.Equal(FirstPages.Code, (await browser.GoAsync(page)).Path);

        // A newer one made at the server while they were typing a name. The one before is good for nothing.
        var (first, its) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        var second = await CodeAsync(foyer);
        Assert.Equal("/welcome/passkey?wrong=1", (await MakeFirstAsync(first, its)).To);
        // Somebody has an account by now, by some other way.
        var (late, lates) = await AlmostFirstAsync(foyer, second, "Alex");
        var asked = (await PostAsync(late, FirstPages.Ask, lates)).Body;
        await AddAsync(foyer, "Sam", MembershipEntity.Adult);
        Assert.Equal(SignInPages.SignIn, (await PostAsync(late, FirstPages.Passkey, lates, ("answer", new MadeUpAuthenticator("foyer.home.example").Make(asked, Public)))).To);
        Assert.Equal("Sam", await AskAsync<string>(foyer.Database, "SELECT string_agg(name, ',') FROM accounts.accounts"));
        Assert.Equal("Sam", await AskAsync<string>(foyer.Database, "SELECT string_agg(name, ',') FROM home.people"));
    }

    /// <summary>A passkey that isn't good uses nothing up, and a failure half way leaves nobody twice.</summary>
    [Fact]
    public async Task What_goes_wrong_at_the_end_can_be_done_again()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        var asked = (await PostAsync(browser, FirstPages.Ask, token)).Body;
        Assert.Equal("/welcome/passkey?wrong=1", (await PostAsync(browser, FirstPages.Passkey, token, ("answer", new MadeUpAuthenticator("foyer.home.example").Make(asked, "https://evil.example")))).To);
        // The home can't be written to.
        await RunAsync(foyer.Database, "ALTER TABLE home.memberships RENAME TO away");
        asked = (await PostAsync(browser, FirstPages.Ask, token)).Body;
        Assert.Equal(HttpStatusCode.InternalServerError, (await PostAsync(browser, FirstPages.Passkey, token, ("answer", new MadeUpAuthenticator("foyer.home.example").Make(asked, Public)))).Status);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"));
        await RunAsync(foyer.Database, "ALTER TABLE home.away RENAME TO memberships");
        // And the accounts can't be, once the home has been: the person is there, and is the same one the next time.
        await RunAsync(foyer.Database, """
            CREATE FUNCTION accounts.no() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''not now''; END';
            CREATE CONSTRAINT TRIGGER no AFTER INSERT ON accounts.accounts DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounts.no();
            """);
        asked = (await PostAsync(browser, FirstPages.Ask, token)).Body;
        Assert.Equal(HttpStatusCode.InternalServerError, (await PostAsync(browser, FirstPages.Passkey, token, ("answer", new MadeUpAuthenticator("foyer.home.example").Make(asked, Public)))).Status);
        Assert.Equal((0L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people")));
        await RunAsync(foyer.Database, "DROP TRIGGER no ON accounts.accounts");
        Assert.Equal("/", (await MakeFirstAsync(browser, token)).To);
        Assert.Equal("1 1 true", await KindsAsync(foyer, "Alex"));
        Assert.Equal((1L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people")));
    }

    /// <summary>A home whose people came from somewhere else. The first one in is who they were there, if they were an adult, and nobody else's place is taken.</summary>
    [Theory]
    [InlineData("alex", 1, 2)]
    [InlineData("Robin", 1, 3)]
    [InlineData("Jo", 1, 3)]
    public async Task The_first_person_may_be_here_already(string name, int kind, int people)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        await RunAsync(foyer.Database, """
            INSERT INTO home.people (id, name, name_key, role, colour, never_signs_in, created_at, updated_at) VALUES
              ('00000000-0000-0000-0000-00000000000a', 'Alex', 'alex', 1, 1, false, now(), now()), ('00000000-0000-0000-0000-00000000000b', 'Robin', 'robin', 2, 2, false, now(), now());
            INSERT INTO home.memberships (household_id, person_id, kind, created_at, updated_at) SELECT h.id, p.id, p.role, now(), now() FROM home.households h, home.people p;
            """);
        var (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), name);
        Assert.Equal("/", (await MakeFirstAsync(browser, token)).To);
        await WriteDownAsync(browser, "/");
        Assert.Equal("/people/new", (await browser.GoAsync("/people/new")).Path);
        Assert.Equal((long)people, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people"));
        Assert.Equal((short)kind, await AskAsync<short>(foyer.Database, "SELECT m.kind FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.subject IS NOT NULL"));
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.name IN ('Alex', 'Robin') AND p.role = CASE p.name WHEN 'Alex' THEN 1 ELSE 2 END"));
    }

    [Fact]
    public async Task The_first_pages_let_nothing_in()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (browser, _) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Al<b>ex\"");
        foreach (var path in new[] { FirstPages.Code, FirstPages.Code + "?wrong=1", FirstPages.Name, FirstPages.Name + "?wrong=1", FirstPages.Passkey, FirstPages.Passkey + "?wrong=1" }) await StrictAsync(browser, path, FirstPages.Ask);
        Assert.DoesNotContain("<b>", (await browser.GoAsync(FirstPages.Name)).Body, StringComparison.Ordinal);
    }
}
