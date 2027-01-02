using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Foyer.IntegrationTests;

/// <summary>A password with an app, and the waits after wrong tries.</summary>
public sealed partial class ProviderTests
{
    private const string Good12 = "four quiet otters swim";

    /// <summary>An app's numbers, each once: Foyer takes five at a time, of the last minute and the next.</summary>
    private sealed class App(string secret)
    {
        private readonly Queue<int> left = new([0, 1, 2, -1]);
        public string Next() => AccountTests.Code(secret, left.Dequeue());
    }

    /// <summary>In the link on a phone, and written out beside the square on a computer.</summary>
    private static string SecretIn(string page) => Regex.Match(WebUtility.HtmlDecode(page), "secret=([A-Z2-7]+)&") is { Success: true } link
        ? link.Groups[1].Value
        : Regex.Match(page, "<code>([^<]+)</code>").Groups[1].Value.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>From the page for a password to the app's numbers, which they type.</summary>
    private static async Task<(string? To, App App)> ChooseAsync(Browser browser, string at, string password, string username = "")
    {
        var token = TokenIn((await browser.GoAsync(at)).Body);
        var then = (await PostAsync(browser, at, token, ("username", username), ("password", password))).To;
        Assert.Equal(at + "/app", then);
        var app = new App(SecretIn((await browser.GoAsync(then!)).Body));
        return ((await PostAsync(browser, at + "/numbers", token, ("numbers", app.Next()))).To, app);
    }

    /// <summary>An account with a password and its app, as the pages would have saved them.</summary>
    private static async Task<(Account Account, App App)> WithPasswordAsync(Arrangement foyer, string name, string password, short? kind = MembershipEntity.Adult)
    {
        var account = await AddAsync(foyer, name, kind, name.ToLowerInvariant());
        var secret = await InAsync(foyer, async s =>
        {
            var (accounts, db) = (s.GetRequiredService<AccountManager>(), s.GetRequiredService<AccountsDbContext>());
            var (them, key) = ((await accounts.FindByIdAsync(account.Id.ToString()))!, accounts.GenerateNewAuthenticatorKey());
            them.PasswordHash = s.GetRequiredService<IPasswordHasher<Account>>().HashPassword(them, password);
            await accounts.SetAppAsync(them, key, Ct);
            Assert.True((await accounts.UpdateAsync(them)).Succeeded);
            return key;
        });
        return (account, new(secret));
    }

    private static async Task<(HttpStatusCode Status, string? To, string Body)> PasswordAsync(Browser browser, string username, string password, string to = "/") =>
        await PostAsync(browser, SignInPages.Password, TokenIn((await browser.GoAsync(SignInPages.Password)).Body), ("username", username), ("password", password), ("to", to));

    private static async Task<(HttpStatusCode Status, string? To, string Body)> NumbersAsync(Browser browser, string numbers, string to = "/") =>
        await PostAsync(browser, SignInPages.Numbers, TokenIn((await browser.GoAsync(SignInPages.Numbers)).Body), ("numbers", numbers), ("to", to));

    private static Browser From(Arrangement foyer, string address)
    {
        var browser = new Browser(foyer);
        browser.Http.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        return browser;
    }

    [Fact]
    public async Task A_password_is_saved_with_an_app_and_then_signs_in()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        // Nobody comes here without having shown who they are.
        foreach (var page in new[] { "", "/app", "/square", "/numbers", "/none" }) Assert.Equal((page, AccountPages.Add), (page, (await browser.GoAsync(AccountPages.NewPassword + page)).Path));
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        Assert.Contains($"href=\"{AccountPages.NewPassword}\"", (await PostAsync(browser, AccountPages.Add, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Adding)))).Body, StringComparison.Ordinal);

        var page1 = (await browser.GoAsync(AccountPages.NewPassword)).Body;
        Assert.Contains("readonly", page1, StringComparison.Ordinal);
        foreach (var (password, why) in new[] { ("short", "Short"), (new string('a', 129), "Long"), ("passwordpassword", "Stolen"), ("four words everybody has", "Stolen"), ("", "Short") })
        {
            var refused = (await PostAsync(browser, AccountPages.NewPassword, token, ("username", "alex"), ("password", password))).To;
            Assert.Equal($"{AccountPages.NewPassword}?wrong={why}", refused);
            Assert.Contains("role=\"alert\"", (await browser.GoAsync(refused!)).Body, StringComparison.Ordinal);
        }

        // Somebody else's name sent in place of theirs counts for nothing.
        Assert.Equal(AccountPages.NewPassword + "/app", (await PostAsync(browser, AccountPages.NewPassword, token, ("username", "robin"), ("password", Good12))).To);
        var secret = SecretIn((await browser.GoAsync(AccountPages.NewPassword + "/app")).Body);
        var square = (await browser.GoAsync(AccountPages.NewPassword + "/square")).Body;
        Assert.Matches("<path d=\"M[^\"]{500,}\" fill=\"#000\"", square);
        Assert.Contains(secret.ToLowerInvariant(), Regex.Match(square, "<code>([^<]+)</code>").Groups[1].Value.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(AccountPages.NewPassword + "/numbers?wrong=1", (await PostAsync(browser, AccountPages.NewPassword + "/numbers", token, ("numbers", "000000"))).To);
        // Nothing of it yet: a password without an app is never there.
        Assert.Equal((0L, 0L), (await AskAsync<long>(foyer.Database, "SELECT count(password_hash) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.authenticator_keys")));
        var (app, kept) = (new App(secret), browser.Jar[ClosedCookies.Name(NewPasswords.Cookie)]);
        Assert.Equal(AccountPages.Account, (await PostAsync(browser, AccountPages.NewPassword + "/numbers", token, ("numbers", app.Next().Insert(3, " ")))).To);
        Assert.Contains("With the numbers from your app", (await browser.GoAsync("/account")).Body, StringComparison.Ordinal);
        // The same again, with a copy of what was between the pages.
        browser.Jar[ClosedCookies.Name(NewPasswords.Cookie)] = kept;
        Assert.Equal(AccountPages.NewPassword + "/numbers?wrong=1", (await PostAsync(browser, AccountPages.NewPassword + "/numbers", token, ("numbers", app.Next()))).To);
        var everything = await AccountTests.EverythingAsync(foyer.Database);
        foreach (var hidden in new[] { Good12, secret }) Assert.DoesNotContain(hidden, everything);

        var other = new Browser(foyer);
        Assert.Equal(SignInPages.Password, (await other.GoAsync(SignInPages.Numbers)).Path);
        Assert.Equal(SignInPages.Password + "?wrong=1&to=%2F", (await PasswordAsync(other, "alex", "four quiet otters sank")).To);
        Assert.Equal(SignInPages.Numbers + "?to=%2Faccount", (await PasswordAsync(other, " ALEX ", Good12, "/account")).To);
        Assert.DoesNotContain(AccountSessions.Cookie, other.Jar.Keys);
        Assert.Equal(SignInPages.Numbers + "?wrong=1&to=%2F", (await NumbersAsync(other, "000000")).To);
        var half = other.Jar[ClosedCookies.Name(ByName.Cookie)];
        Assert.Equal("/account", (await NumbersAsync(other, app.Next(), "/account")).To);
        Assert.Equal("/people", (await other.GoAsync("/people")).Path);
        Assert.Equal(["otp", "pwd"], new JsonWebToken(Access(await TokensAsync(foyer, other))).Claims.Where(c => c.Type == "amr").Select(c => c.Value).Order());
        // What stood for the first half is good for one sign-in.
        var thief = new Browser(foyer);
        thief.Jar[ClosedCookies.Name(ByName.Cookie)] = half;
        Assert.Equal(SignInPages.Numbers + "?wrong=1&to=%2F", (await NumbersAsync(thief, app.Next())).To);
    }

    /// <summary>With a password they can show that it's still them, take their only passkey away, and change it, which puts everyone else out.</summary>
    [Fact]
    public async Task A_password_is_a_whole_way_in()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        await InAsync(foyer, s => Task.FromResult(0));
        var (sam, app) = await WithPasswordAsync(foyer, "Sam", Good12);
        var its = new Browser(foyer);
        its.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        await PasswordAsync(its, "sam", Good12);
        await NumbersAsync(its, app.Next());
        // It's the only way in, so it stays.
        Assert.Contains("only way in", (await its.GoAsync(AccountPages.Password)).Body, StringComparison.Ordinal);
        Assert.Equal(AccountPages.Password, (await its.GoAsync(AccountPages.Password + "/remove")).Path);
        var still = (await its.GoAsync(AccountPages.Add)).Body;
        Assert.DoesNotContain("data-passkey", still, StringComparison.Ordinal);
        var token = TokenIn(still);
        Assert.Equal(AccountPages.Add + "?wrong=1", (await PostAsync(its, AccountPages.Add, token, ("password", Good12), ("numbers", "000000"))).To);
        var add = await PostAsync(its, AccountPages.Add, token, ("password", Good12), ("numbers", app.Next()));
        Assert.Equal(HttpStatusCode.OK, add.Status);
        // They have a password, so there's none to offer.
        Assert.DoesNotContain("Use a password instead", add.Body, StringComparison.Ordinal);

        // Changed, every other browser of theirs is out.
        var elsewhere = await BrowserOfAsync(foyer, sam);
        Assert.Equal(AccountPages.NewPassword, (await PostAsync(its, AccountPages.ChangePassword, token, ("password", Good12), ("numbers", app.Next()))).To);
        var (to, next) = await ChooseAsync(its, AccountPages.NewPassword, "a different set of words");
        Assert.Equal((AccountPages.Account, AccountPages.Account, SignInPages.SignIn), (to, (await its.GoAsync("/account")).Path, (await elsewhere.GoAsync("/account")).Path));
        Assert.Equal(SignInPages.Password + "?wrong=1&to=%2F", (await PasswordAsync(new Browser(foyer), "sam", Good12)).To);
        Assert.StartsWith(SignInPages.Numbers, (await PasswordAsync(new Browser(foyer), "sam", "a different set of words")).To, StringComparison.Ordinal);

        // And beside a passkey it can go.
        var second = await PasskeyOfAsync(foyer, sam);
        Assert.Equal(AccountPages.Account, (await PostAsync(its, AccountPages.Password + "/remove", token, ("password", "a different set of words"), ("numbers", next.Next()))).To);
        Assert.Equal((0L, 0L), (await AskAsync<long>(foyer.Database, "SELECT count(password_hash) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.authenticator_keys")));
        Assert.Contains("only way in", (await its.GoAsync($"/account/passkeys/{IdOf(second)}")).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_home_may_begin_with_a_password()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        Assert.Contains($"href=\"{FirstPages.Password}\"", (await browser.GoAsync(FirstPages.Passkey)).Body, StringComparison.Ordinal);
        Assert.Contains("value=\"alex\"", (await browser.GoAsync(FirstPages.Password)).Body, StringComparison.Ordinal);
        Assert.Equal(FirstPages.Password + "?wrong=Username", (await PostAsync(browser, FirstPages.Password, token, ("username", "a lex"), ("password", Good12))).To);
        var (to, app) = await ChooseAsync(browser, FirstPages.Password, Good12, "lexi");
        Assert.Equal("/", to);
        await WriteDownAsync(browser, "/");
        Assert.Equal("/running", (await browser.GoAsync("/running")).Path);
        var other = new Browser(foyer);
        await PasswordAsync(other, "lexi", Good12);
        Assert.Equal("/", (await NumbersAsync(other, app.Next())).To);
        Assert.Equal("/people", (await other.GoAsync("/people")).Path);
    }

    /// <summary>Five characters of a hash leave the house, and nothing else. When nobody answers, it's asked at their next sign-in; turned off, nothing is ever asked.</summary>
    [Fact]
    public async Task A_stolen_password_is_found_now_or_later()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        foyer.StolenLists.Answering = false;
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        await PostAsync(browser, AccountPages.Add, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Adding)));
        // The list that comes with Foyer holds all the same.
        Assert.EndsWith("Stolen", (await PostAsync(browser, AccountPages.NewPassword, token, ("password", "Password1234"))).To, StringComparison.Ordinal);
        var (to, app) = await ChooseAsync(browser, AccountPages.NewPassword, "four words everybody has");
        Assert.Equal(AccountPages.Account, to);
        foyer.StolenLists.Answering = true;
        var other = new Browser(foyer);
        other.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        await PasswordAsync(other, "alex", "four words everybody has");
        Assert.Equal("/", (await NumbersAsync(other, app.Next())).To);
        foreach (var page in new[] { "/", "/alpha/plan", "/account" }) Assert.Equal((page, AccountPages.Password), (page, (await other.GoAsync(page)).Path));
        // Somebody who came in by passkey isn't held up.
        Assert.Equal("/account", (await browser.GoAsync("/account")).Path);
        // They've just shown both halves, so they aren't asked for them again.
        Assert.Equal(AccountPages.NewPassword, (await PostAsync(other, AccountPages.ChangePassword, TokenIn((await other.GoAsync(AccountPages.ChangePassword)).Body))).To);
        Assert.Equal(AccountPages.Account, (await ChooseAsync(other, AccountPages.NewPassword, Good12)).To);
        Assert.Equal("/alpha/plan", (await other.GoAsync("/alpha/plan")).Path);

        Assert.Equal(3, foyer.StolenLists.Asked.Count);
        Assert.All(foyer.StolenLists.Asked, a => Assert.Matches("^GET https://api\\.pwnedpasswords\\.com/range/[0-9A-F]{5} Add-Padding=true User-Agent=Foyer -$", a));

        await using var quiet = await Arrangement.StartAsync(services, false, null, Own(Public, "--Auth:AskAboutPasswords=false"));
        Assert.Equal((PasswordSays.Fine, PasswordSays.Stolen), await InAsync(quiet, async s => (await s.GetRequiredService<StolenPasswords>().OfAsync("four words everybody has", Ct), await s.GetRequiredService<StolenPasswords>().OfAsync("QWERTYUIOP12", Ct))));
        Assert.Empty(quiet.StolenLists.Asked);
    }

    /// <summary>Wrong tries from one place hold up that place and that name, and never a device the account has signed in on.</summary>
    [Fact]
    public async Task Wrong_tries_bring_waits_and_never_hold_up_a_known_device()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (alex, app) = await WithPasswordAsync(foyer, "Alex", Good12);
        var (sam, _) = await WithPasswordAsync(foyer, "Sam", Good12);
        var home = From(foyer, "192.0.2.7");
        await PasswordAsync(home, "alex", Good12);
        Assert.Equal("/", (await NumbersAsync(home, app.Next())).To);
        home.Jar.TryRemove(AccountSessions.Cookie, out var _);

        // Another browser at the same address: four are free, and the fifth brings the wait, whatever comes then.
        var stranger = From(foyer, "192.0.2.7");
        for (var n = 0; n < 4; n++) Assert.Equal((n, SignInPages.Password + "?wrong=1&to=%2F"), (n, (await PasswordAsync(stranger, "alex", "wrong wrong wrong")).To));
        var fifth = await PasswordAsync(stranger, "ALEX", "wrong wrong wrong");
        Assert.Equal(HttpStatusCode.TooManyRequests, fifth.Status);
        foreach (var says in new[] { "Wait one minute, then try again", "That's five wrong tries.", "I can't get in" }) Assert.Contains(says, WebUtility.HtmlDecode(fifth.Body), StringComparison.Ordinal);
        Assert.DoesNotContain("still works", fifth.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PasswordAsync(stranger, "alex", Good12)).Status);
        // Recovery codes wait by the same count. Another name here, and the same one elsewhere, don't.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(stranger, SignInPages.Code, TokenIn((await stranger.GoAsync(SignInPages.Code)).Body), ("username", "alex"), ("code", TypedCode.New()))).Status);
        Assert.StartsWith(SignInPages.Numbers, (await PasswordAsync(stranger, "sam", Good12)).To, StringComparison.Ordinal);
        Assert.StartsWith(SignInPages.Numbers, (await PasswordAsync(From(foyer, "192.0.2.8"), "alex", Good12)).To, StringComparison.Ordinal);
        // The phone they've used before has its own count, and says that it still works.
        Assert.StartsWith(SignInPages.Numbers, (await PasswordAsync(home, "alex", Good12)).To, StringComparison.Ordinal);
        for (var n = 0; n < 4; n++) Assert.StartsWith(SignInPages.Numbers + "?wrong=1", (await NumbersAsync(home, "000000")).To, StringComparison.Ordinal);
        Assert.Contains("still works, with no wait", (await NumbersAsync(home, "000000")).Body, StringComparison.Ordinal);

        // The next waits are longer, and a day without a wrong one ends it.
        foreach (var (wait, n) in new[] { ("five minutes", "six"), ("15 minutes", "seven"), ("an hour", "eight"), ("an hour", "nine") })
        {
            await RunAsync(foyer.Database, "UPDATE accounts.attempts SET until = now() WHERE until IS NOT NULL");
            var page = WebUtility.HtmlDecode((await PasswordAsync(stranger, "alex", "wrong wrong wrong")).Body);
            Assert.True(page.Contains($"Wait {wait},", StringComparison.Ordinal) && page.Contains($"That's {n} wrong tries.", StringComparison.Ordinal), page);
        }

        Assert.InRange(await AskAsync<double>(foyer.Database, "SELECT extract(epoch FROM max(ends_at) - now())::float8 FROM accounts.attempts"), 23.9 * 3600, 24 * 3600);
        await RunAsync(foyer.Database, "UPDATE accounts.attempts SET ends_at = now()");
        Assert.StartsWith(SignInPages.Numbers, (await PasswordAsync(stranger, "alex", Good12)).To, StringComparison.Ordinal);
        // A right password starts nothing again by itself: only the whole does.
        await PasswordAsync(stranger, "alex", "wrong wrong wrong");
        await PasswordAsync(stranger, "alex", Good12);
        Assert.Equal(1, await AskAsync<int>(foyer.Database, "SELECT max(wrong) FROM accounts.attempts"));
        Assert.Equal("/", (await NumbersAsync(stranger, app.Next())).To);
        // From here alone: what was wrong still counts for the name's day, and for the names tried from this address.
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.attempts WHERE wrong = 1"));
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.attempts"));
    }

    [Fact]
    public async Task Many_tries_at_once_count_as_many()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        await WithPasswordAsync(foyer, "Alex", Good12);
        var browser = From(foyer, "192.0.2.7");
        var token = TokenIn((await browser.GoAsync(SignInPages.Password)).Body);
        var all = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => PostAsync(browser, SignInPages.Password, token, ("username", "alex"), ("password", "wrong wrong wrong"))));
        Assert.Equal((4, 8), (all.Count(a => a.Status == HttpStatusCode.Redirect), all.Count(a => a.Status == HttpStatusCode.TooManyRequests)));
        Assert.Equal(5, await AskAsync<int>(foyer.Database, "SELECT max(wrong) FROM accounts.attempts"));
    }

    /// <summary>A hundred wrong ones from all over hold a password to the account's own devices for the day. A stranger can bring that about, so nothing else is touched.</summary>
    [Fact]
    public async Task A_hundred_wrong_from_everywhere_leave_the_known_devices_alone()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (alex, app) = await WithPasswordAsync(foyer, "Alex", Good12);
        var home = From(foyer, "192.0.2.7");
        await PasswordAsync(home, "alex", Good12);
        await NumbersAsync(home, app.Next());
        for (var n = 0; n < 4; n++) await PasswordAsync(From(foyer, "192.0.2." + (20 + n)), "alex", "wrong wrong wrong");
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.attempts WHERE wrong = 4"));
        await RunAsync(foyer.Database, "UPDATE accounts.attempts SET wrong = 100 WHERE wrong = 4");
        var elsewhere = From(foyer, "192.0.2.90");
        var refused = await PasswordAsync(elsewhere, "alex", Good12);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Contains("too many wrong tries for that name today", refused.Body, StringComparison.Ordinal);
        Assert.Contains("Somebody has tried to guess your password", (await home.GoAsync("/account")).Body, StringComparison.Ordinal);
        home.Jar.TryRemove(AccountSessions.Cookie, out var _);
        Assert.StartsWith(SignInPages.Numbers, (await PasswordAsync(home, "alex", Good12)).To, StringComparison.Ordinal);
        // A recovery code is looked at, and a passkey signs in.
        Assert.Equal(SignInPages.Code + "?wrong=1", (await PostAsync(elsewhere, SignInPages.Code, TokenIn((await elsewhere.GoAsync(SignInPages.Code)).Body), ("username", "alex"), ("code", TypedCode.New()))).To);
        Assert.Equal("/people", (await SignInAsync(elsewhere, await PasskeyOfAsync(foyer, alex), "/people")).Path);
    }

    [Fact]
    public async Task Many_names_from_one_address_are_stopped_whichever_they_are()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        await WithPasswordAsync(foyer, "Alex", Good12);
        var browser = From(foyer, "2001:db8:1:2::7");
        for (var n = 0; n < Attempts.NamesInAnHour; n++) Assert.Equal((n, HttpStatusCode.Redirect), (n, (await PasswordAsync(browser, "nobody" + n, "wrong wrong wrong")).Status));
        // The same network under another number.
        var next = From(foyer, "2001:db8:1:2:ffff::9");
        foreach (var name in new[] { "alex", "nobody99" }) Assert.Contains("too many different names", (await PasswordAsync(next, name, Good12)).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordAsync(next, "nobody3", "wrong wrong wrong")).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordAsync(From(foyer, "2001:db8:1:3::7"), "alex", Good12)).Status);
    }

    private sealed class Counting : IPasswordHasher<Account>
    {
        private readonly PasswordHasher<Account> real = new();
        private int looked;
        public int Took() => Interlocked.Exchange(ref looked, 0);
        public string HashPassword(Account user, string password) => real.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(Account user, string hashedPassword, string providedPassword)
        {
            Interlocked.Increment(ref looked);
            return real.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    /// <summary>A name nobody has, one whose owner has no password or codes, and one with the wrong ones: the same words and the same work, to the letter and the count, waits and all.</summary>
    [Fact]
    public async Task Nobody_is_told_whether_a_name_exists()
    {
        var hashes = new Counting();
        await using var foyer = await Arrangement.StartAsync(services, false, null, null, s => s.AddSingleton<IPasswordHasher<Account>>(hashes), Own(Public));
        await WithPasswordAsync(foyer, "Alex", Good12);
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        await InAsync(foyer, async s =>
        {
            var db = s.GetRequiredService<AccountsDbContext>();
            var whose = await AskAsync<Guid>(foyer.Database, "SELECT id FROM accounts.accounts WHERE username = 'alex'");
            // Three left of them.
            db.RecoveryCodes.AddRange(Enumerable.Range(0, 3).Select(_ => new RecoveryCodeEntity { Id = Guid.CreateVersion7(), AccountId = whose, Hash = hashes.HashPassword(null!, TypedCode.New()), MadeAt = DateTimeOffset.UtcNow }));
            return await db.SaveChangesAsync(Ct);
        });
        var (said, n) = (new Dictionary<string, string>(), 30);
        foreach (var name in new[] { "alex", "sam", "nobody", "", "not a name!", new string('x', 500) })
        {
            var all = new List<string>();
            foreach (var (page, field, wrong) in new[] { (SignInPages.Password, "password", "wrong wrong wrong"), (SignInPages.Password, "password", new string('y', 3000)), (SignInPages.Code, "code", TypedCode.New()), (SignInPages.Code, "code", "no code at all") })
            {
                var browser = From(foyer, "192.0.2." + n++);
                for (var time = 0; time < 6; time++)
                {
                    var token = TokenIn((await browser.GoAsync(page)).Body);
                    hashes.Took();
                    var got = await PostAsync(browser, page, token, ("username", name), (field, wrong));
                    all.Add($"{page} {time}: {got.Status} {got.To} {hashes.Took()} {got.Body}");
                }
            }

            said[name] = string.Join("\n", all);
        }

        Assert.All(said, s => Assert.Equal(said["alex"], s.Value));
        // One for a password and ten for a code, and none once it has to wait.
        Assert.Equal([1, 1, 1, 1, 1, 0, 1, 1, 1, 1, 1, 0, 10, 10, 10, 10, 10, 0, 10, 10, 10, 10, 10, 0],
            Regex.Matches(said["alex"], "(?m)^/sign-in/[a-z]+ [0-9]: [A-Za-z]+ [^ ]* ([0-9]+) ").Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task The_password_pages_let_nothing_in()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        await PostAsync(browser, AccountPages.Add, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Adding)));
        await PostAsync(browser, AccountPages.NewPassword, token, ("password", Good12));
        foreach (var page in new[] { "", "?wrong=Stolen", "/app", "/square", "/none", "/numbers", "/numbers?wrong=1" }) await StrictAsync(browser, AccountPages.NewPassword + page, AccountPages.Ask);
        var app = new App(SecretIn((await browser.GoAsync(AccountPages.NewPassword + "/app")).Body));
        await PostAsync(browser, AccountPages.NewPassword + "/numbers", token, ("numbers", app.Next()));
        foreach (var page in new[] { AccountPages.Password, AccountPages.ChangePassword, AccountPages.Password + "/remove", AccountPages.Username, AccountPages.Username + "?wrong=taken", CodesPages.New, "/account" }) await StrictAsync(browser, page, AccountPages.Ask);

        var stranger = new Browser(foyer);
        foreach (var page in new[] { SignInPages.Password, SignInPages.Password + "?wrong=1", SignInPages.Code, SignInPages.Code + "?wrong=1", SignInPages.Lost, SignInPages.AskAtHome, SignInPages.Nothing }) await StrictAsync(stranger, page, SignInPages.Ask);
        foreach (var page in new[] { InvitationPages.Invitation, InvitationPages.Invitation + "?wrong=1" }) await StrictAsync(stranger, page, InvitationPages.Ask);
        await PasswordAsync(stranger, "alex", Good12);
        await StrictAsync(stranger, SignInPages.Numbers, SignInPages.Ask);
        // Each form wants a word from a page of Foyer's.
        foreach (var at in new[] { SignInPages.Password, SignInPages.Numbers, SignInPages.Code, InvitationPages.Invitation, InvitationPages.Passkey, InvitationPages.Ask, InvitationPages.Password }) Assert.Equal((at, HttpStatusCode.BadRequest), (at, (await PostAsync(stranger, at, "")).Status));
        foreach (var at in new[] { AccountPages.NewPassword, AccountPages.ChangePassword, AccountPages.Password + "/remove", AccountPages.Username, AccountPages.Username + "/save", CodesPages.New, CodesPages.Check }) Assert.Equal((at, HttpStatusCode.BadRequest), (at, (await PostAsync(browser, at, "")).Status));
    }
}
