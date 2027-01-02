using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>What two reviews found by attacking the accounts, each as it was done. Here are those about a way in that's taken away while somebody uses it, and about the one connection.</summary>
public sealed partial class ProviderTests
{
    private const string Sentence = "a long enough sentence", Another = "another long sentence";

    private static Task<(string? To, App App)> NewPasswordAsync(Browser browser) => ChooseAsync(browser, AccountPages.NewPassword, Another);

    private static async Task<Browser> OnAPhoneAsync(Arrangement foyer, MadeUpAuthenticator? phone = null)
    {
        var browser = new Browser(foyer);
        browser.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        if (phone is not null) Assert.Equal(AccountPages.Account, (await SignInAsync(browser, phone, AccountPages.Account)).Path);
        return browser;
    }

    /// <summary>Everything that takes a way in away, done by whose account it is.</summary>
    private static async Task TakeAwayAsync(string how, Arrangement at, Browser browser, MadeUpAuthenticator phone, string? id, string? paper)
    {
        var token = TokenIn((await browser.GoAsync(AccountPages.Username)).Body);
        switch (how)
        {
            case "passkey":
                Assert.Equal(AccountPages.Account, (await PostAsync(browser, $"{AccountPages.Passkeys}/{id}/remove", token, ("answer", await StillAsync(browser, phone, token, AccountPages.Removing(id!))))).To);
                break;
            case "password":
                Assert.Equal(AccountPages.Account, (await PostAsync(browser, AccountPages.Password + "/remove", token, ("answer", await StillAsync(browser, phone, token, AccountPages.Dropping)))).To);
                break;
            case "new password":
                Assert.Equal(AccountPages.NewPassword, (await PostAsync(browser, AccountPages.ChangePassword, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Changing)))).To);
                Assert.Equal(AccountPages.Account, (await NewPasswordAsync(browser)).To);
                break;
            case "recovery":
                Assert.Equal(AgainPages.Again, (await RecoverAsync(await OnAPhoneAsync(at), "alex", paper!)).To);
                break;
        }
    }

    /// <summary>A thief who was in for a moment makes an invitation for another's place, to use once they've been put out.</summary>
    [Theory]
    [InlineData("passkey")]
    [InlineData("password")]
    [InlineData("new password")]
    [InlineData("recovery")]
    public async Task An_invitation_goes_with_whoever_is_put_out(string how)
    {
        await using var foyer = await LettingInAsync(services);
        var (alex, _) = await WithPasswordAsync(foyer, "Alex", Sentence);
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var phone = await PasskeyOfAsync(foyer, alex);
        var browser = await OnAPhoneAsync(foyer, phone);
        var paper = await PaperOfAsync(foyer, browser, phone);
        var second = await AddWayAsync(browser, phone, TokenIn((await browser.GoAsync(AccountPages.Add)).Body));
        var code = await InviteAsync(browser, phone, await PersonAsync(foyer, "Sam"));
        await TakeAwayAsync(how, foyer, browser, phone, IdOf(second), paper[0]);
        var fresh = new Browser(foyer);
        Assert.Equal(InvitationPages.Invitation + "?wrong=1", (await PostAsync(fresh, InvitationPages.Invitation, TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body), ("code", code))).To);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.one_time_codes"));
    }

    /// <summary>Makes one kind of change take as long as a slow disk might, so that what overlaps it always does.</summary>
    private static Task SlowlyAsync(Arrangement foyer, string when, string table) => RunAsync(foyer.Database,
        $"CREATE FUNCTION accounts.slowly() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN PERFORM pg_sleep(2); RETURN NEW; END'; CREATE TRIGGER slowly BEFORE {when} ON accounts.{table} FOR EACH ROW EXECUTE FUNCTION accounts.slowly()");

    /// <summary>A thief signs in with what's just being taken from them, in another container. Their way in was good when it was looked at.</summary>
    [Theory]
    [InlineData("passkey")]
    [InlineData("password")]
    [InlineData("new password")]
    [InlineData("recovery")]
    public async Task A_sign_in_that_overlaps_a_removal_leaves_nothing_behind(string how)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        await using var other = await BesideAsync(foyer, services);
        var (alex, app) = await WithPasswordAsync(foyer, "Alex", Sentence);
        var phone = await PasskeyOfAsync(foyer, alex);
        var browser = await OnAPhoneAsync(other, phone);
        var paper = await PaperOfAsync(other, browser, phone);
        var second = await AddWayAsync(browser, phone, TokenIn((await browser.GoAsync(AccountPages.Add)).Body));

        var thief = await OnAPhoneAsync(foyer);
        Func<Task<(HttpStatusCode Status, string? To, string Body)>> enter;
        if (how == "passkey" || how == "recovery")
        {
            var token = TokenIn((await thief.GoAsync(SignInPages.SignIn)).Body);
            var answer = second.Answer((await PostAsync(thief, SignInPages.Ask, token)).Body, Public);
            enter = () => PostAsync(thief, SignInPages.SignIn, token, ("answer", answer), ("to", AccountPages.Account));
        }
        else
        {
            await PasswordAsync(thief, "alex", Sentence, AccountPages.Account);
            var token = TokenIn((await thief.GoAsync(SignInPages.Numbers)).Body);
            enter = () => PostAsync(thief, SignInPages.Numbers, token, ("numbers", app.Next()), ("to", AccountPages.Account));
        }

        await SlowlyAsync(foyer, "INSERT", "sessions");
        var entering = enter();
        await Task.Delay(700, Ct);
        await TakeAwayAsync(how, other, browser, phone, IdOf(second), paper[0]);
        await entering;
        Assert.Equal(SignInPages.SignIn, (await thief.GoAsync(AccountPages.Username)).Path);
    }

    /// <summary>The same without anything made slow: many at once, close to the removal.</summary>
    [Fact]
    public async Task Signing_in_again_and_again_while_its_removed_gets_nobody_in()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        for (var round = 0; round < 12; round++)
        {
            var second = await AddWayAsync(browser, phone, token);
            var (at, answer) = ($"{AccountPages.Passkeys}/{IdOf(second)}/remove", await StillAsync(browser, phone, token, AccountPages.Removing(IdOf(second))));
            var thieves = await Task.WhenAll(Enumerable.Range(0, 4).Select(async n =>
            {
                var thief = new Browser(foyer);
                var its = TokenIn((await thief.GoAsync(SignInPages.SignIn)).Body);
                return (Browser: thief, Token: its, Answer: second.Answer((await PostAsync(thief, SignInPages.Ask, its)).Body, Public));
            }));
            await Task.WhenAll([
                Task.Delay(round * 4, Ct).ContinueWith(_ => PostAsync(browser, at, token, ("answer", answer)), TaskScheduler.Default).Unwrap(),
                .. thieves.Select((t, n) => Task.Delay(n * 8, Ct).ContinueWith(_ => PostAsync(t.Browser, SignInPages.SignIn, t.Token, ("answer", t.Answer), ("to", AccountPages.Account)), TaskScheduler.Default).Unwrap()),
            ]);
            foreach (var thief in thieves) Assert.Equal(SignInPages.SignIn, (await thief.Browser.GoAsync(AccountPages.Account)).Path);
            Assert.Equal(AccountPages.Account, (await browser.GoAsync(AccountPages.Account)).Path);
        }
    }

    /// <summary>A thief is in, and saves something to come back by just as they're put out: their session stood when the request began.</summary>
    [Theory]
    [InlineData("passkey")]
    [InlineData("password")]
    [InlineData("codes")]
    [InlineData("invitation")]
    [InlineData("username")]
    public async Task Nothing_is_saved_by_a_session_that_ended_meanwhile(string what)
    {
        await using var foyer = await LettingInAsync(services);
        await using var other = await BesideAsync(foyer, services);
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var person = await PersonAsync(foyer, "Sam");
        var thief = await OnAPhoneAsync(foyer, phone);
        var paper = await PaperOfAsync(foyer, thief, phone);
        var token = TokenIn((await thief.GoAsync(AccountPages.Add)).Body);
        Task<string> AskedAsync(string about) => StillAsync(thief, phone, token, about);
        Func<Task> save;
        switch (what)
        {
            case "passkey":
                var making = OptionsIn((await PostAsync(thief, AccountPages.Add, token, ("answer", await AskedAsync(AccountPages.Adding)))).Body);
                var made = new MadeUpAuthenticator("foyer.home.example").Make(making, Public);
                save = () => PostAsync(thief, AccountPages.Passkeys, token, ("answer", made));
                break;
            case "password":
                await MayChooseAsync(thief, phone, token);
                Assert.Equal(AccountPages.NewPassword + "/app", (await PostAsync(thief, AccountPages.NewPassword, token, ("password", Sentence))).To);
                var app = new App(SecretIn((await thief.GoAsync(AccountPages.NewPassword + "/app")).Body));
                save = () => PostAsync(thief, AccountPages.NewPassword + "/numbers", token, ("numbers", app.Next()));
                break;
            case "codes":
                await PostAsync(thief, CodesPages.New, token, ("answer", await AskedAsync(CodesPages.Making)));
                var codes = CodesIn((await thief.GoAsync(CodesPages.Codes)).Body);
                // Whichever is asked for.
                save = async () =>
                {
                    foreach (var code in codes) await PostAsync(thief, CodesPages.Check, token, ("code", code));
                };
                break;
            case "invitation":
                var letting = await AskedAsync(InvitationPages.Letting(person));
                save = () => PostAsync(thief, $"{InvitationPages.LetIn}/{person}", token, ("answer", letting));
                break;
            default:
                var renaming = await AskedAsync(AccountPages.Renaming("lexi"));
                save = () => PostAsync(thief, AccountPages.Username + "/save", token, ("username", "lexi"), ("answer", renaming));
                break;
        }

        Task<string> AllAsync() => AskAsync<string>(foyer.Database, """
            SELECT (SELECT count(*) FROM accounts.passkeys) || ' ' || (SELECT count(*) FROM accounts.one_time_codes) || ' ' || (SELECT md5(string_agg(hash, '' ORDER BY id)) FROM accounts.recovery_codes) || ' '
                || (SELECT string_agg(username || coalesce(password_hash, ''), ' ' ORDER BY username) FROM accounts.accounts)
            """);
        var before = await AllAsync();
        await SlowlyAsync(foyer, "UPDATE", "recovery_codes");
        var recovering = RecoverAsync(await OnAPhoneAsync(other), "alex", paper[0]);
        // The hashes of all ten are looked at first.
        for (var n = 0; n < 200 && await AskAsync<long>(foyer.Database, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep'") == 0; n++) await Task.Delay(25, Ct);
        await save();
        Assert.Equal(AgainPages.Again, (await recovering).To);
        Assert.Equal(before, await AllAsync());
    }

    /// <summary>To where a password may be chosen, by somebody who has none.</summary>
    private static async Task MayChooseAsync(Browser browser, MadeUpAuthenticator phone, string token) =>
        Assert.Equal(AccountPages.NewPassword, (await PostAsync(browser, AccountPages.ChangePassword, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Changing)))).To);

    /// <summary>"Use a password instead" asks who it is for itself, and what it gives is over as soon as they do something else, or ten minutes after it began.</summary>
    [Fact]
    public async Task Leave_to_add_a_way_in_is_for_that_one_way_and_ends_with_it()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        async Task<bool> MayAsync() => (await browser.GoAsync(AccountPages.NewPassword)).Path == AccountPages.NewPassword;
        // Shown for a passkey, it's good for no password, whether one is then made or not.
        var added = await PostAsync(browser, AccountPages.Add, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Adding)));
        Assert.Contains($"href=\"{AccountPages.ChangePassword}\"", added.Body, StringComparison.Ordinal);
        Assert.False(await MayAsync());
        await AddWayAsync(browser, phone, token);
        Assert.False(await MayAsync());
        Assert.Equal(AccountPages.ChangePassword + "?wrong=1", (await PostAsync(browser, AccountPages.ChangePassword, token)).To);
        Assert.Contains("You're about to add a password", WebUtility.HtmlDecode((await browser.GoAsync(AccountPages.ChangePassword)).Body), StringComparison.Ordinal);

        // Given for a password, it ends with anything else: going back, another way in, and the time it has, which choosing one doesn't begin again.
        foreach (var gone in new[] { AccountPages.Account, AccountPages.Add, AccountPages.Username })
        {
            await MayChooseAsync(browser, phone, token);
            Assert.True(await MayAsync());
            await browser.GoAsync(gone);
            Assert.False(await MayAsync(), gone);
        }

        await MayChooseAsync(browser, phone, token);
        using (var form = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("password", Sentence)]))
        using (var chosen = await browser.Http.PostAsync(AccountPages.NewPassword, form, Ct))
        {
            var age = System.Text.RegularExpressions.Regex.Match(string.Join('\n', chosen.Headers.GetValues("Set-Cookie")), ClosedCookies.Name(NewPasswords.Cookie) + "=.*max-age=([0-9]+)").Groups[1].Value;
            Assert.InRange(int.Parse(age, System.Globalization.CultureInfo.InvariantCulture), 1, 599);
        }

        await RunAsync(foyer.Database, "UPDATE accounts.accounts SET made_at = now() - interval '1 year'; UPDATE accounts.passkeys SET made_at = now() - interval '1 year'");
        Assert.DoesNotContain("A way in was added", (await browser.GoAsync(AccountPages.Account)).Body, StringComparison.Ordinal);
        await AddWayAsync(browser, phone, token);
        var page = (await browser.GoAsync(AccountPages.Account)).Body;
        foreach (var says in new[] { "A way in was added to your account lately", "Added today" }) Assert.Contains(says, page, StringComparison.Ordinal);
    }

    /// <summary>The thief still has the lost phone when its owner comes back by a code. They may sign in with it, as it isn't removed yet, and then take nothing away without showing who they are.</summary>
    [Fact]
    public async Task Only_whoever_typed_the_code_says_whats_lost_without_being_asked()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var paper = await PaperOfAsync(foyer, browser, phone);
        var back = await OnAPhoneAsync(foyer);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(back, "alex", paper[0])).To);
        var page = (await back.GoAsync(AgainPages.Again)).Body;
        var made = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(CodesPages.Codes, (await PostAsync(back, AgainPages.Again, TokenIn(page), ("answer", made.Make(OptionsIn(page), Public)))).To);
        await WriteDownAsync(back, "/");
        Assert.Equal(AgainPages.Lost, (await back.GoAsync("/account")).Path);

        var thief = new Browser(foyer);
        var lost = await SignInAsync(thief, phone, "/account");
        Assert.Equal(AgainPages.Lost, lost.Path);
        Assert.Contains("Somebody came back to this account", lost.Body, StringComparison.Ordinal);
        var token = TokenIn(lost.Body);
        foreach (var sure in new (string, string)[][] { [], [("sure", "1")] })
        {
            Assert.Contains("Is it still you", (await PostAsync(thief, AgainPages.Lost + "/remove", token, [("id", IdOf(made)), .. sure])).Body, StringComparison.Ordinal);
            Assert.Contains("Is it still you", (await PostAsync(thief, AgainPages.Lost, token, sure)).Body, StringComparison.Ordinal);
        }

        Assert.Equal((2L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts WHERE recovered_at IS NOT NULL")));
        // Shown, it's theirs to do. And the one who came back does it at once.
        Assert.Contains("Is it still you", (await PostAsync(thief, AgainPages.Lost, token, ("sure", "1"), ("answer", await StillAsync(thief, phone, token, AccountPages.Adding)))).Body, StringComparison.Ordinal);
        Assert.Equal(AgainPages.Lost, (await PostAsync(back, AgainPages.Lost + "/remove", TokenIn((await back.GoAsync(AgainPages.Lost)).Body), ("id", IdOf(phone)))).To);
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"));
        Assert.Equal(SignInPages.SignIn, (await thief.GoAsync("/account")).Path);
        Assert.DoesNotContain("came-back", Access(await TokensAfterAsync(foyer, back)), StringComparison.Ordinal);
    }

    private static async Task<System.Text.Json.JsonElement> TokensAfterAsync(Arrangement foyer, Browser back)
    {
        await PostAsync(back, AgainPages.Lost, TokenIn((await back.GoAsync(AgainPages.Lost)).Body), ("others", "1"));
        return await TokensAsync(foyer, back);
    }

    private static async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Answer)> SayingAsync(Browser browser, HttpMethod how, string path, (string What, string How, string From) says, params (string Key, string Value)[] form)
    {
        using var ask = new HttpRequestMessage(how, path) { Headers = { { "Sec-Fetch-Dest", says.What }, { "Sec-Fetch-Mode", says.How }, { "Sec-Fetch-Site", says.From } } };
        if (how == HttpMethod.Post) ask.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
        var got = await browser.Http.SendAsync(ask, Ct);
        return (got.StatusCode, await got.Content.ReadAsStringAsync(Ct), got);
    }

    /// <summary>A script that got into an ordinary page of Foyer's is at the same address, with the same cookies and a token of its own. It reads none of the strict pages and sends none of their forms.</summary>
    [Fact]
    public async Task A_script_in_another_page_reads_and_sends_nothing_strict()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var strict = TokenIn((await browser.GoAsync(CodesPages.New)).Body);
        await PostAsync(browser, CodesPages.New, strict, ("answer", await StillAsync(browser, phone, strict, CodesPages.Making)));
        var codes = CodesIn((await browser.GoAsync(CodesPages.Codes)).Body);
        Assert.Equal(10, codes.Length);
        foreach (var (what, how) in new[] { ("empty", "cors"), ("empty", "same-origin"), ("empty", "navigate"), ("iframe", "navigate"), ("object", "navigate"), ("image", "no-cors"), ("document", "cors") })
        {
            foreach (var page in new[] { CodesPages.Codes, CodesPages.Check, AccountPages.Account, SignInPages.SignIn, FirstPages.Code })
            {
                var (status, body, _) = await SayingAsync(browser, HttpMethod.Get, page, (what, how, "same-origin"));
                Assert.Equal((what, page, HttpStatusCode.Forbidden, ""), (what, page, status, body));
            }
        }

        // Its own page's token is no good here, as what a form sends. Nor is theirs, had it one, sent by the script itself or from another site.
        var (ordinary, asPage) = (TokenIn((await browser.GoAsync("/people/new")).Body), ("document", "navigate", "same-origin"));
        Assert.NotEqual("", ordinary);
        var number = codes.Select(c => ("code", c)).ToArray();
        foreach (var code in number)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SayingAsync(browser, HttpMethod.Post, CodesPages.Check, asPage, ("__RequestVerificationToken", ordinary), code)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SayingAsync(browser, HttpMethod.Post, CodesPages.Check, ("empty", "cors", "same-origin"), ("__RequestVerificationToken", strict), code)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SayingAsync(browser, HttpMethod.Post, CodesPages.Check, ("document", "navigate", "same-site"), ("__RequestVerificationToken", strict), code)).Status);
        }

        Assert.Equal(0L, await CodesLeftAsync(foyer));
        // What the one script asks for is no page, and takes no other page's token.
        Assert.Equal(HttpStatusCode.Forbidden, (await SayingAsync(browser, HttpMethod.Post, AccountPages.Ask, asPage, ("__RequestVerificationToken", strict), ("what", "x"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SayingAsync(browser, HttpMethod.Post, AccountPages.Ask, ("empty", "cors", "same-origin"), ("__RequestVerificationToken", ordinary), ("what", "x"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SayingAsync(browser, HttpMethod.Post, AccountPages.Ask, ("empty", "cors", "same-origin"), ("__RequestVerificationToken", strict), ("what", "x"))).Status);

        // Opened by another page, a strict one is out of its reach; and no other page may ask for a passkey.
        foreach (var page in new[] { "/", "/people", "/no-such-page" })
        {
            using var got = await browser.Http.GetAsync(page, Ct);
            Assert.Equal((page, false, "publickey-credentials-get=(), publickey-credentials-create=()"), (page, got.Headers.Contains("Cross-Origin-Opener-Policy"), got.Headers.GetValues("Permissions-Policy").Single()));
        }

        // A browser that doesn't say what it's asking for is told so, and gets nothing.
        var old = new Browser(foyer) { SaysWhatFor = false };
        foreach (var (name, value) in browser.Jar) old.Jar[name] = value;
        var refused = await old.GoAsync(CodesPages.Codes);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Contains("This browser is too old", refused.Body, StringComparison.Ordinal);
        Assert.Empty(CodesIn(refused.Body));
    }

    /// <summary>A home that signs in with another provider sees nothing of it.</summary>
    [Fact]
    public async Task Without_its_own_accounts_Foyer_says_nothing_new()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = foyer.Address };
        foreach (var page in new[] { "/", "/account", "/sign-in", "/denied" })
        {
            using var got = await http.GetAsync(page, Ct);
            Assert.Equal((page, false, false), (page, got.Headers.Contains("Cross-Origin-Opener-Policy"), got.Headers.Contains("Permissions-Policy")));
        }
    }

    /// <summary>A stranger at the sign-in page costs the accounts' one connection nothing: it isn't asked before there's something to ask about. Here it answers nobody.</summary>
    [Fact]
    public async Task The_sign_in_pages_wait_for_no_database()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex");
        // Whether there's anybody yet is asked until there is.
        Assert.Equal(SignInPages.SignIn, (await new Browser(foyer).GoAsync(FirstPages.Code)).Path);
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var held = await data.OpenConnectionAsync(Ct);
        await using var all = await held.BeginTransactionAsync(Ct);
        await using (var stop = new Npgsql.NpgsqlCommand("LOCK TABLE accounts.accounts, accounts.sessions, accounts.devices, accounts.passkeys, accounts.attempts IN ACCESS EXCLUSIVE MODE", held, all)) await stop.ExecuteNonQueryAsync(Ct);
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        soon.CancelAfter(TimeSpan.FromSeconds(10));
        foreach (var page in new[] { SignInPages.SignIn, SignInPages.Other, SignInPages.Password, SignInPages.Code, SignInPages.Lost, SignInPages.Nothing })
        {
            using var got = await new Browser(foyer).Http.GetAsync(page, soon.Token);
            Assert.Equal((page, HttpStatusCode.OK), (page, got.StatusCode));
        }
    }

    /// <summary>The pages for signing in have an allowance of their own, so whatever else asks from a home locks nobody out. It ends too, or one address could keep everybody's sign-in busy.</summary>
    [Fact]
    public async Task The_sign_in_pages_have_an_allowance_of_their_own()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public, "--Home:RateSignedOut=120"));
        await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex");
        async Task<int> UntilRefusedAsync(Browser from, string page)
        {
            for (var n = 0; n < 5000; n++)
            {
                using var got = await from.Http.GetAsync(page, Ct);
                if (got.StatusCode == HttpStatusCode.TooManyRequests) return n;
            }

            return int.MaxValue;
        }

        using var busy = From(foyer, "192.0.2.7").Http;
        for (var n = 0; n < 120 + 20; n++) (await busy.GetAsync("/v1/people", Ct)).Dispose();
        var sitting = From(foyer, "192.0.2.7");
        Assert.InRange(await UntilRefusedAsync(sitting, SignInPages.SignIn), 120, 120 * 3);
        using var others = await From(foyer, "192.0.2.8").Http.GetAsync(SignInPages.SignIn, Ct);
        Assert.Equal(HttpStatusCode.OK, others.StatusCode);
    }

    /// <summary>What the browser sent to each container, as it came.</summary>
    private sealed class Seen : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public ConcurrentQueue<(int Port, string Path, string Cookies)> All { get; } = [];

        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            Microsoft.AspNetCore.Builder.UseExtensions.Use(app, async (HttpContext context, RequestDelegate go) =>
            {
                All.Enqueue((context.Connection.LocalPort, context.Request.Path, context.Request.Headers.Cookie.ToString()));
                await go(context);
            });
            next(app);
        };
    }

    /// <summary>A part's container has no use for what Foyer's accounts keep in a browser, and with it could be somebody there. It gets the session and the forms' cookie, and its own.</summary>
    [Fact]
    public async Task No_part_is_given_what_the_accounts_keep_in_a_browser()
    {
        var seen = new Seen();
        await using var foyer = await Arrangement.StartAsync(services, true, null, null, s => s.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(seen), Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var browser = new Browser(foyer);
        Assert.Equal("/alpha/plan", (await SignInAsync(browser, phone, "/alpha/plan")).Path);
        browser.Jar["alpha-kind"] = "a";
        seen.All.Clear();
        Assert.Contains(browser.Jar.Keys, k => k == AccountSessions.Cookie);
        // A page, a card on Home, and a form.
        foreach (var page in new[] { "/alpha/plan", "/" }) Assert.Equal((page, HttpStatusCode.OK), (await browser.GoAsync(page)) is var (p, s, _) ? (p, s) : default);
        await PostAsync(browser, "/alpha/plan", "");
        var (front, parts) = (foyer.Address.Port, seen.All.Where(s => s.Port != foyer.Address.Port).ToList());
        Assert.Contains(seen.All, s => s.Port == front && s.Cookies.Contains(AccountSessions.Cookie, StringComparison.Ordinal));
        foreach (var at in new[] { "/alpha/plan", "/alpha/_parts/card" }) Assert.Contains(parts, s => s.Path == at && s.Cookies.Contains("__Host-foyer.session", StringComparison.Ordinal) && s.Cookies.Contains("alpha-kind=a", StringComparison.Ordinal));
        Assert.All(parts, s => Assert.DoesNotMatch("__Host-foyer\\.(?!session|af=)", s.Cookies));
    }

    /// <summary>How often somebody waited in vain for a connection of this name.</summary>
    private sealed class Waits : IDisposable
    {
        private readonly MeterListener listener = new();
        public ConcurrentQueue<string> InVain { get; } = [];

        public Waits(string name)
        {
            listener.InstrumentPublished = (i, l) =>
            {
                if (i.Meter.Name == "Npgsql" && i.Name.EndsWith(".timeouts", StringComparison.Ordinal)) l.EnableMeasurementEvents(i);
            };
            void Heard(long count, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                foreach (var tag in tags)
                {
                    if (count > 0 && tag.Value is string pool && pool == name) InVain.Enqueue(pool);
                }
            }

            listener.SetMeasurementEventCallback<int>((_, n, tags, _) => Heard(n, tags));
            listener.SetMeasurementEventCallback<long>((_, n, tags, _) => Heard(n, tags));
            listener.Start();
        }

        public void Dispose() => listener.Dispose();
    }

    /// <summary>Each container has one connection for the accounts. Whoever asked for a second while holding it would stop everybody's sign-in until it gave up, so everything there is, is done once with nobody waiting.</summary>
    [Fact]
    public async Task One_connection_is_enough_for_everything()
    {
        var name = "one-" + Guid.NewGuid().ToString("N")[..8];
        await using var foyer = await LettingInAsync(services, false, $"--ConnectionStrings:accounts={{database}};Timeout=1;Application Name={name}");
        using var waits = new Waits(name);
        // It hears them.
        await using (var held = Npgsql.NpgsqlDataSource.Create(new Npgsql.NpgsqlConnectionStringBuilder(foyer.Database) { ApplicationName = name, MaxPoolSize = 1, MinPoolSize = 0, Timeout = 1 }.ConnectionString))
        {
            await using var one = await held.OpenConnectionAsync(Ct);
            await Assert.ThrowsAsync<Npgsql.NpgsqlException>(async () => await held.OpenConnectionAsync(Ct));
            Assert.NotEmpty(waits.InVain);
            waits.InVain.Clear();
        }

        var (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        var (_, phone) = await MakeFirstAsync(browser, token);
        var paper = await WriteDownAsync(browser, "/");
        foreach (var page in new[] { "/", "/people", "/settings", AccountPages.Account, AccountPages.Username }) Assert.Equal((page, HttpStatusCode.OK), ((await browser.GoAsync(page)) is var (p, s, _) ? (p, s) : default));
        var (sam, app) = await WithPasswordAsync(foyer, "Sam", Sentence);
        Assert.NotNull(sam);
        await Arrangement.SettleAsync();
        var theirs = await OnAPhoneAsync(foyer);
        await PasswordAsync(theirs, "sam", Sentence);
        Assert.Equal("/", (await NumbersAsync(theirs, app.Next())).To);
        Assert.Equal("/people", (await theirs.GoAsync("/people")).Path);

        // Who runs Foyer is known for two seconds, and asked for in the middle of it all after that.
        var code = await InviteAsync(browser, phone, await PersonAsync(foyer, "Sam"));
        var fresh = await OnAPhoneAsync(foyer);
        token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        Assert.Equal(InvitationPages.Passkey, (await PostAsync(fresh, InvitationPages.Invitation, token, ("code", code))).To);
        var answer = new MadeUpAuthenticator("foyer.home.example").Make((await PostAsync(fresh, InvitationPages.Ask, token)).Body, Public);
        await Task.Delay(2200, Ct);
        Assert.Equal(CodesPages.Codes, (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", answer))).To);
        await WriteDownAsync(fresh, "/");
        Assert.Equal("/people", (await fresh.GoAsync("/people")).Path);

        var second = await AddWayAsync(browser, phone, TokenIn((await browser.GoAsync(AccountPages.Add)).Body));
        await Task.Delay(2200, Ct);
        await TakeAwayAsync("passkey", foyer, browser, phone, IdOf(second), null);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(fresh, "alex", paper[0])).To);
        Assert.Empty(waits.InVain);
    }
}
