using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>Recovery codes, a password with an app, and the ways back in (docs/design/accounts.md, step 4).</summary>
public sealed partial class ProviderTests
{
    private static string[] CodesIn(string page) => [.. Regex.Matches(page, "<code>([0-9a-z-]{19})</code>").Select(m => m.Groups[1].Value)];

    /// <summary>They write down the ten on the page and type back the one that's asked for.</summary>
    private static async Task<string[]> WriteDownAsync(Browser browser, string then)
    {
        var codes = CodesIn((await browser.GoAsync(CodesPages.Codes)).Body);
        Assert.Equal(AccountManager.RecoveryCodes, codes.Distinct().Count());
        var page = await browser.GoAsync(CodesPages.Check);
        var asked = int.Parse(Regex.Match(page.Body, "Type number ([0-9]+) from your paper").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(CodesPages.Check + "?wrong=1", (await PostAsync(browser, CodesPages.Check, TokenIn(page.Body), ("code", codes[asked % codes.Length]))).To);
        Assert.Equal(then, (await PostAsync(browser, CodesPages.Check, TokenIn(page.Body), ("code", codes[asked - 1].ToUpperInvariant().Replace('-', ' ')))).To);
        return codes;
    }

    private static Task<long> CodesLeftAsync(Arrangement foyer) => AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.recovery_codes WHERE used_at IS NULL");

    /// <summary>A new Foyer isn't begun until its first person has codes on paper: wherever they go, the codes come first.</summary>
    [Fact]
    public async Task The_first_person_writes_their_codes_down_before_anything_else()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        await MakeFirstAsync(browser, token);
        foreach (var page in new[] { "/", "/alpha/plan", "/account", AccountPages.Add, CodesPages.New, "/sign-in" }) Assert.Equal((page, CodesPages.Codes), (page, (await browser.GoAsync(page)).Path));
        var shown = (await browser.GoAsync("/")).Body;
        foreach (var says in new[] { "Step 3 of 3", "<h1>Ten codes to keep on paper</h1>", "Your username: <strong>alex</strong>", "With your passport is a good place.", "I've written them down" }) Assert.Contains(says, WebUtility.HtmlDecode(shown), StringComparison.Ordinal);
        // The same ten when they look again, and none is kept anywhere until one has been typed back.
        Assert.Equal(CodesIn(shown), CodesIn((await browser.GoAsync(CodesPages.Codes)).Body));
        Assert.Equal(0L, await CodesLeftAsync(foyer));
        foreach (var page in new[] { CodesPages.Codes, CodesPages.Check, CodesPages.Check + "?wrong=1" }) await StrictAsync(browser, page, AccountPages.Ask);
        var codes = await WriteDownAsync(browser, "/");
        Assert.Equal(CodesIn(shown), codes);
        Assert.Equal("/", (await browser.GoAsync("/")).Path);
        Assert.Equal(10L, await CodesLeftAsync(foyer));
        var everything = await AccountTests.EverythingAsync(foyer.Database);
        Assert.All(codes, c => Assert.DoesNotContain(c, everything));
        Assert.Contains("10 of 10 left", (await browser.GoAsync("/account")).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_codes_ask_who_it_is_and_end_the_old_once_one_is_typed_back()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        Assert.Contains("None left", (await browser.GoAsync("/account")).Body, StringComparison.Ordinal);
        // No codes without showing who they are, and an answer for something else is no good.
        Assert.Equal(CodesPages.New, (await browser.GoAsync(CodesPages.Codes)).Path);
        var token = TokenIn((await browser.GoAsync(CodesPages.New)).Body);
        Assert.Equal(CodesPages.New + "?wrong=1", (await PostAsync(browser, CodesPages.New, token)).To);
        Assert.Equal(CodesPages.New + "?wrong=1", (await PostAsync(browser, CodesPages.New, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Adding)))).To);
        async Task MakeAsync() => Assert.Equal(CodesPages.Codes, (await PostAsync(browser, CodesPages.New, token, ("answer", await StillAsync(browser, phone, token, CodesPages.Making)))).To);
        await MakeAsync();
        var kept = browser.Jar[ClosedCookies.Name(PaperCodes.Cookie)];
        var first = await WriteDownAsync(browser, "/account");
        var hashes = await AskAsync<string>(foyer.Database, "SELECT string_agg(hash, ' ' ORDER BY id) FROM accounts.recovery_codes");

        // The same page again brings nothing back.
        browser.Jar[ClosedCookies.Name(PaperCodes.Cookie)] = kept;
        await WriteDownAsync(browser, "/account");
        Assert.Equal(hashes, await AskAsync<string>(foyer.Database, "SELECT string_agg(hash, ' ' ORDER BY id) FROM accounts.recovery_codes"));

        // Shown and not written down, the old ones still work.
        await MakeAsync();
        Assert.Equal(hashes, await AskAsync<string>(foyer.Database, "SELECT string_agg(hash, ' ' ORDER BY id) FROM accounts.recovery_codes"));
        var second = await WriteDownAsync(browser, "/account");
        Assert.Empty(first.Intersect(second));
        Assert.Equal((10L, 10L), (await CodesLeftAsync(foyer), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.recovery_codes")));
        // Another browser's page is no good in this one.
        var other = await BrowserOfAsync(foyer, await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"));
        await MakeAsync();
        other.Jar[ClosedCookies.Name(PaperCodes.Cookie)] = browser.Jar[ClosedCookies.Name(PaperCodes.Cookie)];
        Assert.Equal(CodesPages.New, (await other.GoAsync(CodesPages.Check)).Path);
    }

    private static async Task<(HttpStatusCode Status, string? To, string Body)> RecoverAsync(Browser browser, string username, string code) =>
        await PostAsync(browser, SignInPages.Code, TokenIn((await browser.GoAsync(SignInPages.Code)).Body), ("username", username), ("code", code));

    /// <summary>Codes on paper, as the pages would have saved them.</summary>
    private static async Task<string[]> PaperOfAsync(Arrangement foyer, Browser browser, MadeUpAuthenticator phone)
    {
        var token = TokenIn((await browser.GoAsync(CodesPages.New)).Body);
        Assert.Equal(CodesPages.Codes, (await PostAsync(browser, CodesPages.New, token, ("answer", await StillAsync(browser, phone, token, CodesPages.Making)))).To);
        return await WriteDownAsync(browser, "/account");
    }

    [Fact]
    public async Task A_code_from_paper_lets_them_make_a_new_way_in_and_nothing_else()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var codes = await PaperOfAsync(foyer, browser, phone);
        await RunAsync(foyer.Database, "UPDATE accounts.accounts SET password_hash = 'old'");
        var fresh = new Browser(foyer);
        fresh.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(fresh, "sam", codes[3])).To);
        Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(fresh, "alex", TypedCode.New())).To);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(fresh, " Alex", codes[3].ToUpperInvariant().Replace('-', ' '))).To);
        // Everywhere else is out, and the old password and the devices are gone. Their passkeys stay.
        Assert.Equal(SignInPages.SignIn, (await browser.GoAsync("/account")).Path);
        Assert.Equal((9L, 0L, 1L, 1L), (await CodesLeftAsync(foyer), await AskAsync<long>(foyer.Database, "SELECT count(password_hash) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.devices"),
            await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys")));
        // This one goes nowhere but to a new way in.
        foreach (var page in new[] { "/", "/people", "/account", AccountPages.Add, AccountPages.Username, CodesPages.Codes, AccountPages.NewPassword }) Assert.Equal((page, AgainPages.Again), (page, (await fresh.GoAsync(page)).Path));
        var page1 = (await fresh.GoAsync(AgainPages.Again)).Body;
        foreach (var says in new[] { "You're in. Cross that code out", "Everywhere else is signed out", "on this phone" }) Assert.Contains(says, WebUtility.HtmlDecode(page1), StringComparison.Ordinal);
        foreach (var page in new[] { AgainPages.Again, AgainPages.Again + "?wrong=1", AgainPages.Password }) await StrictAsync(fresh, page, AccountPages.Ask);
        page1 = (await fresh.GoAsync(AgainPages.Again)).Body;
        var token = TokenIn(page1);
        Assert.Equal(AgainPages.Again, (await PostAsync(fresh, AccountPages.Add, token)).To);
        Assert.Equal(AgainPages.Again + "?wrong=1", (await PostAsync(fresh, AgainPages.Again, token, ("answer", "{}"))).To);
        page1 = (await fresh.GoAsync(AgainPages.Again)).Body;
        var made = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(CodesPages.Codes, (await PostAsync(fresh, AgainPages.Again, token, ("answer", made.Make(OptionsIn(page1), Public)))).To);
        // Then ten new codes, and the old paper is good for nothing.
        Assert.Equal(CodesPages.Codes, (await fresh.GoAsync("/people")).Path);
        Assert.DoesNotContain("Step 3", (await fresh.GoAsync(CodesPages.Codes)).Body, StringComparison.Ordinal);
        await WriteDownAsync(fresh, "/");
        // And last, what of the old is lost: until that's said, nothing else opens.
        foreach (var page in new[] { "/", "/people", "/account", CodesPages.New }) Assert.Equal((page, AgainPages.Lost), (page, (await fresh.GoAsync(page)).Path));
        await StrictAsync(fresh, AgainPages.Lost, AccountPages.Ask);
        var lost = WebUtility.HtmlDecode((await fresh.GoAsync(AgainPages.Lost)).Body);
        // It's another session by now, and a form from before it isn't good any more.
        token = TokenIn(lost);
        foreach (var says in new[] { "Is anything lost?", "Alex's phone", "Used today", "aria-label=\"Remove Alex's phone\"", "name=\"others\" value=\"1\" checked" }) Assert.Contains(says, lost, StringComparison.Ordinal);
        var old = WebEncoders.Base64UrlEncode(await AskAsync<byte[]>(foyer.Database, "SELECT id FROM accounts.passkeys ORDER BY made_at LIMIT 1"));
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(fresh, AgainPages.Lost, "", ("gone", old))).Status);
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"));
        // One has to stay. All of them ticked is none.
        var all = Regex.Matches(lost, "name=\"gone\" value=\"([^\"]+)\"").Select(m => ("gone", m.Groups[1].Value)).ToArray();
        Assert.Equal((2, AgainPages.Lost + "?wrong=1"), (all.Length, (await PostAsync(fresh, AgainPages.Lost, token, all)).To));
        Assert.Contains("One way in has to stay", (await fresh.GoAsync(AgainPages.Lost + "?wrong=1")).Body, StringComparison.Ordinal);
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"));
        // Removing one signs the others out, ticked or not.
        Assert.Equal("/", (await PostAsync(fresh, AgainPages.Lost, token, ("gone", old))).To);
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"));
        Assert.Equal(("/people", AccountPages.Account, AccountPages.Account), ((await fresh.GoAsync("/people")).Path, (await fresh.GoAsync(AgainPages.Again)).Path, (await fresh.GoAsync(AgainPages.Lost)).Path));
        Assert.Equal(SignInPages.SignIn, (await browser.GoAsync("/account")).Path);
        foreach (var used in codes[3..5]) Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(new Browser(foyer), "alex", used)).To);
        Assert.Equal("/people", (await SignInAsync(new Browser(foyer), made, "/people")).Path);
    }

    /// <summary>A code is good once, for one of two at the same moment.</summary>
    [Fact]
    public async Task A_code_from_paper_works_once()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var codes = await PaperOfAsync(foyer, browser, phone);
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => RecoverAsync(new Browser(foyer), "alex", codes[0])));
        Assert.Equal([AgainPages.Again, SignInPages.Code + "?wrong=1"], both.Select(b => b.To).Order());
        Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(new Browser(foyer), "alex", codes[0])).To);

        // With a password in place of a passkey.
        var fresh = new Browser(foyer);
        fresh.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        await RecoverAsync(fresh, "alex", codes[1]);
        Assert.Equal(CodesPages.Codes, (await ChooseAsync(fresh, AgainPages.Password, Good12)).To);
        await WriteDownAsync(fresh, "/");
        // Not ticked, what was signed in before is so again, which it wasn't meanwhile; and the codes of a recovery that was left unfinished stay used.
        Assert.Equal(SignInPages.SignIn, (await browser.GoAsync("/account")).Path);
        await PostAsync(fresh, AgainPages.Lost, TokenIn((await fresh.GoAsync(AgainPages.Lost)).Body));
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.sessions s WHERE ended_at IS NULL AND 'hwk' = ANY(methods)"));
        var found = new Browser(foyer);
        await RunAsync(foyer.Database, "DELETE FROM accounts.attempts");
        Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(found, "alex", codes[2])).To);
    }

    [Fact]
    public async Task A_username_is_changed_by_one_who_is_still_them()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var token = TokenIn((await browser.GoAsync(AccountPages.Username)).Body);
        foreach (var (to, why) in new[] { ("SAM", "taken"), ("admin", "taken"), ("a", "1"), ("<b>", "1"), ("", "1") }) Assert.Equal((to, AccountPages.Username + "?wrong=" + why), (to, (await PostAsync(browser, AccountPages.Username, token, ("username", to))).To));
        Assert.Contains("Your username will be <strong>lexi</strong>", (await PostAsync(browser, AccountPages.Username, token, ("username", "lexi"))).Body, StringComparison.Ordinal);
        // Shown for one name, it's good for no other.
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(browser, AccountPages.Username + "/save", token, ("username", "other"), ("answer", await StillAsync(browser, phone, token, AccountPages.Renaming("lexi"))))).Status);
        Assert.Equal("alex", await AskAsync<string>(foyer.Database, "SELECT username FROM accounts.accounts WHERE name = 'Alex'"));
        Assert.Equal(AccountPages.Account, (await PostAsync(browser, AccountPages.Username + "/save", token, ("username", "lexi"), ("answer", await StillAsync(browser, phone, token, AccountPages.Renaming("lexi"))))).To);
        Assert.Equal("lexi LEXI", await AskAsync<string>(foyer.Database, "SELECT username || ' ' || username_key FROM accounts.accounts WHERE name = 'Alex'"));
    }

    private static Task<Guid> PersonAsync(Arrangement foyer, string name) => AskAsync<Guid>(foyer.Database, $"SELECT id FROM home.people WHERE name = '{name}'");

    private static async Task<string> InviteAsync(Browser browser, MadeUpAuthenticator phone, Guid person)
    {
        var at = $"{InvitationPages.LetIn}/{person}";
        var page = await browser.GoAsync(at);
        Assert.Equal((at, HttpStatusCode.OK), (page.Path, page.Status));
        var token = TokenIn(page.Body);
        var sent = await PostAsync(browser, at, token, ("answer", await StillAsync(browser, phone, token, InvitationPages.Letting(person))));
        Assert.Contains($"<code>{Public}{InvitationPages.Invitation}</code>", sent.Body, StringComparison.Ordinal);
        return Regex.Match(sent.Body, "<code>([0-9a-z-]{19})</code>").Groups[1].Value;
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_adult_lets_somebody_back_in_with_a_new_account(bool split)
    {
        await using var foyer = await LettingInAsync(services, split);
        var (alex, sam) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"), await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"));
        var (phone, old, browser) = (await PasskeyOfAsync(foyer, alex), await PasskeyOfAsync(foyer, sam), new Browser(foyer));
        await SignInAsync(browser, phone, "/");
        var person = await PersonAsync(foyer, "Sam");
        await RunAsync(foyer.Database, $"UPDATE accounts.accounts SET runs_foyer = true WHERE username = 'sam'; INSERT INTO home.person_access (person_id, what, allowed, updated_at) VALUES ('{person}', 'alpha', true, now()), ('{person}', 'beta', false, now())");
        Assert.Contains($"href=\"{InvitationPages.LetIn}/{person}\" hx-boost=\"false\"", (await browser.GoAsync($"/people/{person}")).Body, StringComparison.Ordinal);
        await StrictAsync(browser, $"{InvitationPages.LetIn}/{person}", AccountPages.Ask);
        // Asked who they are, every time.
        Assert.EndsWith("?wrong=1", (await PostAsync(browser, $"{InvitationPages.LetIn}/{person}", TokenIn((await browser.GoAsync($"{InvitationPages.LetIn}/{person}")).Body))).To, StringComparison.Ordinal);
        var first = await InviteAsync(browser, phone, person);
        var code = await InviteAsync(browser, phone, person);

        var fresh = new Browser(foyer);
        fresh.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        var token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        Assert.Equal(InvitationPages.Invitation, (await fresh.GoAsync(InvitationPages.Passkey)).Path);
        // A newer one ends the one before.
        foreach (var wrong in new[] { first, TypedCode.New(), "" }) Assert.Equal(InvitationPages.Invitation + "?wrong=1", (await PostAsync(fresh, InvitationPages.Invitation, token, ("code", wrong))).To);
        Assert.Equal(InvitationPages.Passkey, (await PostAsync(fresh, InvitationPages.Invitation, token, ("code", code.ToUpperInvariant()))).To);
        foreach (var page in new[] { InvitationPages.Passkey, InvitationPages.Passkey + "?wrong=1", InvitationPages.Password }) await StrictAsync(fresh, page, InvitationPages.Ask);
        Assert.Contains("Welcome back, Sam", (await fresh.GoAsync(InvitationPages.Passkey)).Body, StringComparison.Ordinal);
        Assert.Equal(InvitationPages.Passkey + "?wrong=1", (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", "{}"))).To);
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"));
        var made = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(CodesPages.Codes, (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", made.Make((await PostAsync(fresh, InvitationPages.Ask, token)).Body, Public)))).To);
        await WriteDownAsync(fresh, "/");
        Assert.Equal("/people", (await fresh.GoAsync("/people")).Path);

        // The place is theirs, with what was closed to Sam and nothing that was opened. An adult is asked whether it's them.
        Assert.Equal((2L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people"), await AskAsync<long>(foyer.Database, $"SELECT count(*) FROM home.sign_ins WHERE person_id = '{person}' AND unconfirmed AND username = 'sam2'")));
        Assert.Equal("beta false", await AskAsync<string>(foyer.Database, $"SELECT string_agg(what || ' ' || allowed, ', ') FROM home.person_access WHERE person_id = '{person}'"));
        Assert.Equal("sam true, sam2 false", await AskAsync<string>(foyer.Database, "SELECT string_agg(username || ' ' || runs_foyer, ', ' ORDER BY username) FROM accounts.accounts WHERE name = 'Sam'"));
        Assert.Contains("Sam", (await browser.GoAsync("/attention")).Body, StringComparison.Ordinal);
        var late = new Browser(foyer);
        // The code was good once. The old account still opens, and has no place here.
        Assert.Equal(InvitationPages.Invitation + "?wrong=1", (await PostAsync(late, InvitationPages.Invitation, TokenIn((await late.GoAsync(InvitationPages.Invitation)).Body), ("code", code))).To);
        var lost = new Browser(foyer);
        Assert.Equal(AccountPages.Account, (await SignInAsync(lost, old, "/account")).Path);
        Assert.NotEqual(HttpStatusCode.OK, (await lost.GoAsync("/people")) is var (p, s, _) && p == "/people" ? s : HttpStatusCode.Forbidden);
    }

    private const string HomeSavesNothing = "CREATE OR REPLACE FUNCTION home.no() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''cut short''; END'; CREATE TRIGGER no BEFORE UPDATE ON home.sign_ins FOR EACH ROW EXECUTE FUNCTION home.no()";

    /// <summary>The account is saved and then the home, which are two. When the second fails the home is as it was, and the next page, or Foyer's next start, puts it right.</summary>
    [Theory]
    [InlineData("page")]
    [InlineData("start")]
    [InlineData("half")]
    [InlineData("refused")]
    public async Task Let_back_in_and_cut_short_its_put_right_by_itself(string by)
    {
        await using var foyer = await LettingInAsync(services);
        var (alex, sam) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"), await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"));
        var (phone, browser) = (await PasskeyOfAsync(foyer, alex), new Browser(foyer));
        await SignInAsync(browser, phone, "/");
        var person = await PersonAsync(foyer, "Sam");
        var code = await InviteAsync(browser, phone, person);
        var fresh = new Browser(foyer);
        var token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        await PostAsync(fresh, InvitationPages.Invitation, token, ("code", code));
        var made = new MadeUpAuthenticator("foyer.home.example");
        await RunAsync(foyer.Database, HomeSavesNothing);
        Assert.Equal(CodesPages.Codes, (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", made.Make((await PostAsync(fresh, InvitationPages.Ask, token)).Body, Public)))).To);
        Task<string> PlaceAsync() => AskAsync<string>(foyer.Database, $"SELECT CASE p.subject WHEN '{sam.Subject}' THEN 'old' ELSE 'new' END || CASE WHEN a.place_to_take IS NULL THEN '' ELSE ' to do' END FROM home.people p LEFT JOIN accounts.accounts a ON a.username = 'sam2' WHERE p.id = '{person}'");
        Assert.Equal("old to do", await PlaceAsync());
        // It fails again, and nothing of Foyer opens meanwhile.
        Assert.Equal(HttpStatusCode.InternalServerError, (await fresh.GoAsync("/people")).Status);
        Assert.Equal("old to do", await PlaceAsync());
        await RunAsync(foyer.Database, "DROP TRIGGER no ON home.sign_ins");
        switch (by)
        {
            case "start":
                await using (await BesideAsync(foyer, services)) Assert.Equal("new", await PlaceAsync());
                break;
            case "half":
                // The home had it, and the account hadn't heard. Whoever let them in is gone by then, which changes nothing.
                var from = await AskAsync<string>(foyer.Database, "SELECT place_taken_from FROM accounts.accounts WHERE username = 'sam2'");
                await fresh.GoAsync("/account");
                await RunAsync(foyer.Database, $"UPDATE accounts.accounts SET place_to_take = '{person}', place_taken_from = '{from}', let_in_by = NULL WHERE username = 'sam2'");
                Assert.Equal("new to do", await PlaceAsync());
                break;
            case "refused":
                // Whoever let them in is no adult here by now: the account was never anywhere, and goes.
                await RunAsync(foyer.Database, "UPDATE home.memberships m SET kind = 2 FROM home.people p WHERE p.id = m.person_id AND p.name = 'Alex'");
                await Arrangement.SettleAsync();
                Assert.Equal(SignInPages.SignIn, (await fresh.GoAsync("/account")).Path);
                Assert.Equal(("old", 2L), (await PlaceAsync(), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts")));
                return;
        }

        await WriteDownAsync(fresh, "/");
        Assert.Equal(("/people", "new"), ((await fresh.GoAsync("/people")).Path, await PlaceAsync()));
        Assert.Equal((2L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people"), await AskAsync<long>(foyer.Database, $"SELECT count(*) FROM home.sign_ins WHERE person_id = '{person}' AND unconfirmed")));
    }

    /// <summary>The first person is saved in the home and then in the accounts. Cut short between them and begun anew, with another code in another browser, they're still one person.</summary>
    [Fact]
    public async Task The_first_person_cut_short_is_one_person_all_the_same()
    {
        await using var foyer = await LettingInAsync(services);
        var (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        // Only as it's all saved at the end.
        await RunAsync(foyer.Database, "CREATE FUNCTION accounts.no() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''cut short''; END'; CREATE CONSTRAINT TRIGGER no AFTER INSERT ON accounts.accounts DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounts.no()");
        var phone = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(HttpStatusCode.InternalServerError, (await PostAsync(browser, FirstPages.Passkey, token, ("answer", phone.Make((await PostAsync(browser, FirstPages.Ask, token)).Body, Public)))).Status);
        Assert.Equal((0L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people")));
        await RunAsync(foyer.Database, "DROP TRIGGER no ON accounts.accounts");
        (browser, token) = await AlmostFirstAsync(foyer, await CodeAsync(foyer), "Alex");
        Assert.Equal("/", (await MakeFirstAsync(browser, token)).To);
        await WriteDownAsync(browser, "/");
        Assert.Equal("/people/new", (await browser.GoAsync("/people/new")).Path);
        Assert.Equal((1L, 1L), (await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.people"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.sign_ins")));
    }

    /// <summary>Until step 8 tells everybody of it, nobody is let back in by another, and no page says that they could be.</summary>
    [Fact]
    public async Task Letting_somebody_back_in_is_offered_nowhere_yet()
    {
        var (foyer, browser, _) = await SignedInAsync(services);
        await using var _ = foyer;
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var sam = await PersonAsync(foyer, "Sam");
        Assert.DoesNotContain("back in", (await browser.GoAsync($"/people/{sam}")).Body, StringComparison.Ordinal);
        foreach (var page in new[] { SignInPages.Lost, SignInPages.Nothing }) Assert.DoesNotMatch("(?i)adult", (await browser.GoAsync(page)).Body);
        foreach (var page in new[] { SignInPages.AskAtHome, InvitationPages.Invitation, InvitationPages.Passkey, InvitationPages.Password, $"{InvitationPages.LetIn}/{sam}", $"{InvitationPages.LetIn}/{sam}/cancel" })
            Assert.Equal((page, HttpStatusCode.NotFound), (page, (await browser.GoAsync(page)).Status));
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        foreach (var page in new[] { InvitationPages.Invitation, InvitationPages.Passkey, InvitationPages.Ask, InvitationPages.Password, $"{InvitationPages.LetIn}/{sam}" })
            Assert.InRange((int)(await PostAsync(browser, page, token)).Status, 400, 499);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.one_time_codes"));
    }

    /// <summary>An invitation is for the account they've lost. Found again, or another by now, it's good for nothing; and until then an adult can see that it's there and take it back.</summary>
    [Fact]
    public async Task An_invitation_ends_when_its_not_needed()
    {
        await using var foyer = await LettingInAsync(services);
        var (alex, sam) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"), await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"));
        var (phone, its, browser, person) = (await PasskeyOfAsync(foyer, alex), await PasskeyOfAsync(foyer, sam), new Browser(foyer), await PersonAsync(foyer, "Sam"));
        await SignInAsync(browser, phone, "/");
        var fresh = new Browser(foyer);
        var token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        async Task<bool> IsGoodAsync(string code) => (await PostAsync(fresh, InvitationPages.Invitation, token, ("code", code))).To == InvitationPages.Passkey;

        Assert.DoesNotContain("Cancel the invitation", (await browser.GoAsync($"{InvitationPages.LetIn}/{person}")).Body, StringComparison.Ordinal);
        var code = await InviteAsync(browser, phone, person);
        Assert.True(await IsGoodAsync(code));
        Assert.Contains($"href=\"{InvitationPages.LetIn}/{person}/cancel\"", (await browser.GoAsync($"{InvitationPages.LetIn}/{person}")).Body, StringComparison.Ordinal);
        var page = await browser.GoAsync($"{InvitationPages.LetIn}/{person}/cancel");
        Assert.Contains("Cancel the invitation for Sam?", page.Body, StringComparison.Ordinal);
        Assert.Equal("/people/" + person, (await PostAsync(browser, $"{InvitationPages.LetIn}/{person}/cancel", TokenIn(page.Body))).To);
        Assert.False(await IsGoodAsync(code));
        Assert.DoesNotContain("Cancel the invitation", (await browser.GoAsync($"{InvitationPages.LetIn}/{person}")).Body, StringComparison.Ordinal);

        // They signed in as before after all.
        code = await InviteAsync(browser, phone, person);
        await SignInAsync(new Browser(foyer), its, "/account");
        Assert.False(await IsGoodAsync(code));
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.one_time_codes"));

        // They sign in with something else by now, which an adult gave them.
        code = await InviteAsync(browser, phone, person);
        await RunAsync(foyer.Database, $"UPDATE home.people SET subject = 'another' WHERE id = '{person}'");
        Assert.False(await IsGoodAsync(code));
    }

    /// <summary>The pages of it are as strict as the others.</summary>
    [Fact]
    public async Task The_invitation_pages_let_nothing_in()
    {
        await using var foyer = await LettingInAsync(services);
        await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex");
        var stranger = new Browser(foyer);
        await StrictAsync(stranger, SignInPages.AskAtHome, SignInPages.Ask);
        foreach (var page in new[] { InvitationPages.Invitation, InvitationPages.Invitation + "?wrong=1" }) await StrictAsync(stranger, page, InvitationPages.Ask);
        foreach (var at in new[] { InvitationPages.Invitation, InvitationPages.Passkey, InvitationPages.Ask, InvitationPages.Password }) Assert.Equal((at, HttpStatusCode.BadRequest), (at, (await PostAsync(stranger, at, "")).Status));
        Assert.Contains("An adult there can invite you again", (await stranger.GoAsync(SignInPages.Nothing)).Body, StringComparison.Ordinal);
    }

    /// <summary>Nobody but a confirmed adult of this home, about somebody else; and an invitation is worth no more than who made it, when it's used.</summary>
    [Fact]
    public async Task Only_an_adult_who_still_is_one_lets_anybody_back_in()
    {
        await using var foyer = await LettingInAsync(services);
        var (alex, _, robin, jo) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"), await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"), await AddAsync(foyer, "Robin", MembershipEntity.Child, "robin"), await AddAsync(foyer, "Jo", null, "jo"));
        var sam = await PersonAsync(foyer, "Sam");
        var (phone, browser) = (await PasskeyOfAsync(foyer, alex), new Browser(foyer));
        await SignInAsync(browser, phone, "/");
        async Task RefusedAsync(Account who, Guid about)
        {
            var (its, theirs) = (await PasskeyOfAsync(foyer, who), new Browser(foyer));
            await SignInAsync(theirs, its, "/account");
            var at = $"{InvitationPages.LetIn}/{about}";
            var token = TokenIn((await theirs.GoAsync(AccountPages.Add)).Body);
            Assert.Contains("That can't be done", WebUtility.HtmlDecode((await theirs.GoAsync(at)).Body), StringComparison.Ordinal);
            Assert.Contains("That can't be done", WebUtility.HtmlDecode((await PostAsync(theirs, at, token, ("answer", await StillAsync(theirs, its, token, InvitationPages.Letting(about))))).Body), StringComparison.Ordinal);
            await PostAsync(theirs, at + "/cancel", token);
        }

        var code = await InviteAsync(browser, phone, sam);
        foreach (var who in new[] { robin, jo }) await RefusedAsync(who, sam);
        await RefusedAsync(alex, await PersonAsync(foyer, "Alex"));
        await RefusedAsync(alex, Guid.NewGuid());
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.one_time_codes"));

        var fresh = new Browser(foyer);
        var token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        Task<(HttpStatusCode Status, string? To, string Body)> TypeAsync() => PostAsync(fresh, InvitationPages.Invitation, token, ("code", code));
        Assert.Equal(InvitationPages.Passkey, (await TypeAsync()).To);
        // Whoever made it is a child here by now.
        await RunAsync(foyer.Database, "UPDATE home.memberships m SET kind = 2 FROM home.people p WHERE p.id = m.person_id AND p.name = 'Alex'");
        await Arrangement.SettleAsync();
        Assert.Equal(InvitationPages.Invitation + "?wrong=1", (await TypeAsync()).To);
        var made = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(InvitationPages.Passkey + "?wrong=1", (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", made.Make((await PostAsync(fresh, InvitationPages.Ask, token)).Body, Public)))).To);
        await RunAsync(foyer.Database, "UPDATE home.memberships m SET kind = 1 FROM home.people p WHERE p.id = m.person_id AND p.name = 'Alex'");
        await Arrangement.SettleAsync();
        Assert.Equal(InvitationPages.Passkey, (await TypeAsync()).To);
        // Taken back.
        Assert.Equal("/people/" + sam, (await PostAsync(browser, $"{InvitationPages.LetIn}/{sam}/cancel", TokenIn((await browser.GoAsync(AccountPages.Add)).Body))).To);
        Assert.Equal(InvitationPages.Invitation + "?wrong=1", (await TypeAsync()).To);
        // And seven days are all it has.
        code = await InviteAsync(browser, phone, sam);
        await RunAsync(foyer.Database, "UPDATE accounts.one_time_codes SET ends_at = ends_at - interval '7 days'");
        Assert.Equal(InvitationPages.Invitation + "?wrong=1", (await TypeAsync()).To);
    }
}
