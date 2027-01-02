using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foyer.Host.Accounts;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>Foyer as the provider its own pages and API sign in to (ADR-0029), whole and split. Here a browser is given its account's session by hand; the pages are in ProviderTests.Pages.cs.</summary>
public sealed partial class ProviderTests(Services services)
{
    private const string Public = "https://foyer.home.example";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private static string[] Own(string at = "http://localhost:{front}", params string[] more) => ["--Auth:Authority=", "--Auth:Own=true", "--Auth:PublicUrl=" + at, .. more];

    /// <summary>A browser. Foyer's public name is known nowhere, so a request for it is taken to the front as a proxy would.</summary>
    private sealed class Browser : DelegatingHandler
    {
        private readonly int port;
        private readonly string at;
        public ConcurrentDictionary<string, string> Jar { get; } = [];
        public HttpClient Http { get; }
        /// <summary>One from before 2023 doesn't.</summary>
        public bool SaysWhatFor { get; init; } = true;

        private static bool IsStrictly(string path) => new[] { AccountPages.Account, SignInPages.SignIn, FirstPages.Code, Foyer.Host.Auth.AskingAgain.GoOn }.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));

        public Browser(Arrangement foyer) : base(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        {
            (port, at) = (foyer.Address.Port, At(foyer));
            Http = new HttpClient(this) { BaseAddress = new(at) };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(new Uri(at).Authority, request.RequestUri!.Authority);
            request.Headers.Host = new Uri(at).Authority;
            if (request.RequestUri.Scheme == "https") request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
            request.RequestUri = new Uri($"http://127.0.0.1:{port}{request.RequestUri.PathAndQuery}");
            // What a browser says of each thing it asks for. On the strict pages nothing else is taken: a page is opened, a form is sent, and their one script asks.
            if (SaysWhatFor && !request.Headers.Contains("Sec-Fetch-Dest") && IsStrictly(request.RequestUri.AbsolutePath))
            {
                var (get, asks) = (request.Method == HttpMethod.Get, request.RequestUri.AbsolutePath is var path && (path.EndsWith("/ask", StringComparison.Ordinal) || path == SignInPages.Ask));
                request.Headers.Add("Sec-Fetch-Dest", asks ? "empty" : "document");
                request.Headers.Add("Sec-Fetch-Mode", asks ? "cors" : "navigate");
                request.Headers.Add("Sec-Fetch-Site", get ? "none" : "same-origin");
            }

            if (!Jar.IsEmpty) request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", Jar.Select(c => $"{c.Key}={c.Value}")));
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var all) ? all : []) Keep(set);
            return response;
        }

        public void Keep(string set)
        {
            var pair = set.Split(';')[0].Split('=', 2);
            if (pair[1].Length == 0) Jar.TryRemove(pair[0], out _); else Jar[pair[0]] = pair[1];
        }

        /// <summary>To the end of what it's sent on to.</summary>
        public async Task<(string Path, HttpStatusCode Status, string Body)> GoAsync(string to)
        {
            for (var n = 0; n < 8; n++)
            {
                using var r = await Http.GetAsync(to, Ct);
                if (r.StatusCode != HttpStatusCode.Redirect) return (new Uri(new Uri(at), to).AbsolutePath, r.StatusCode, await r.Content.ReadAsStringAsync(Ct));
                to = r.Headers.Location!.OriginalString;
            }

            throw new InvalidOperationException("Round and round: " + to);
        }
    }

    private static string At(Arrangement foyer) => foyer.Front.Services.GetRequiredService<IConfiguration>()["Auth:PublicUrl"]!;

    /// <summary>A second container of the same Foyer, which can read what the first has closed.</summary>
    private static Task<Arrangement> BesideAsync(Arrangement foyer, Services services) => Arrangement.StartOnAsync(foyer.Database, services, false, null, null, null,
        Own(Public, "--DataProtection:KeysPath=" + foyer.Front.Services.GetRequiredService<IConfiguration>()["DataProtection:KeysPath"]));

    /// <summary>With letting somebody back in on, which it's nowhere yet.</summary>
    private static Task<Arrangement> LettingInAsync(Services services, bool split = false, params string[] more) =>
        Arrangement.StartAsync(services, split, null, null, s => s.AddSingleton(new LetBackIn.Offer(true)), Own(Public, more));

    private static async Task<T> InAsync<T>(Arrangement foyer, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    /// <summary>An account, and their place in the home.</summary>
    private static async Task<Account> AddAsync(Arrangement foyer, string name, short? kind, string? username = null)
    {
        var account = await InAsync(foyer, async s =>
        {
            var manager = s.GetRequiredService<AccountManager>();
            var made = manager.New(name, username);
            Assert.True((await manager.CreateAsync(made)).Succeeded);
            return made;
        });
        if (kind is { } place) await InAsync(foyer, async s =>
        {
            var (db, now) = (s.GetRequiredService<HomeDbContext>(), DateTimeOffset.UtcNow);
            var person = new PersonEntity { Id = Guid.CreateVersion7(), Name = name, NameKey = name.ToLowerInvariant(), Colour = 1, Role = (short)(place == MembershipEntity.Child ? 2 : 1), Subject = account.Subject, CreatedAt = now, UpdatedAt = now };
            db.Add(person);
            db.Add(new SignInEntity { Id = Guid.CreateVersion7(), PersonId = person.Id, Subject = account.Subject, Issuer = At(foyer) + "/", LinkedAt = now });
            db.Add(new MembershipEntity { HouseholdId = await db.Households.Select(h => h.Id).SingleAsync(Ct), PersonId = person.Id, Kind = place, CreatedAt = now, UpdatedAt = now });
            return await db.SaveChangesAsync(Ct);
        });
        return account;
    }

    /// <summary>What the sign-in page will do once somebody has shown who they are.</summary>
    private static async Task<Browser> BrowserOfAsync(Arrangement foyer, Account? account)
    {
        var browser = new Browser(foyer);
        if (account is not null) await InAsync(foyer, async s =>
        {
            var context = new DefaultHttpContext { RequestServices = s };
            (context.Request.Scheme, context.Request.Host) = ("https", new HostString("foyer.home.example"));
            var (now, id) = (DateTimeOffset.UtcNow, Guid.NewGuid());
            await s.GetRequiredService<AccountsDbContext>().BulkInsertAsync([new SessionEntity { Id = id, AccountId = account.Id, Methods = ["hwk", "user"], MadeAt = now, ProvedAt = now, UsedAt = now, EndsAt = now.AddDays(30) }], Ct);
            await context.SignInAsync(AccountSessions.Scheme, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sid", id.ToString("N"))], AccountSessions.Scheme)));
            foreach (var set in context.Response.Headers.SetCookie) browser.Keep(set!);
            return 0;
        });
        return browser;
    }

    private static string Word(Arrangement foyer) => foyer.Front.Services.GetRequiredService<FoyerItself>().Word();

    private static (string Verifier, string Challenge) Proof()
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    /// <summary>Asked for as Foyer's own pages do, with one thing or another wrong.</summary>
    private static async Task<HttpResponseMessage> AuthorizeAsync(Arrangement foyer, Browser browser, string challenge, params (string Key, string? Value)[] instead)
    {
        var asks = new Dictionary<string, string?>
        {
            ["client_id"] = "foyer-web", ["response_type"] = "code", ["redirect_uri"] = At(foyer) + "/signin-oidc", ["scope"] = "openid profile foyer offline_access", ["state"] = "s", ["nonce"] = "n",
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
        };
        foreach (var (key, value) in instead) asks[key] = value;
        return await browser.Http.GetAsync("/connect/authorize" + QueryString.Create(asks.Where(a => a.Value is not null)), Ct);
    }

    private static string? Said(HttpResponseMessage r, string what) => r.Headers.Location is { IsAbsoluteUri: true } to ? Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(to.Query).TryGetValue(what, out var v) ? (string?)v : null : null;

    private static async Task<JsonElement> TokenAsync(Arrangement foyer, params (string Key, string? Value)[] asks)
    {
        var all = new Dictionary<string, string?> { ["client_id"] = "foyer-web", ["client_secret"] = Word(foyer), ["redirect_uri"] = At(foyer) + "/signin-oidc" };
        foreach (var (key, value) in asks) all[key] = value;
        using var r = await new Browser(foyer).Http.PostAsync("/connect/token", new FormUrlEncodedContent(all.Where(a => a.Value is not null).Select(a => KeyValuePair.Create(a.Key, a.Value!))), Ct);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync(Ct)).RootElement;
    }

    private static async Task<JsonElement> TokensAsync(Arrangement foyer, Browser browser, string scope = "openid profile foyer offline_access")
    {
        var (verifier, challenge) = Proof();
        using var r = await AuthorizeAsync(foyer, browser, challenge, ("scope", scope));
        var tokens = await TokenAsync(foyer, ("grant_type", "authorization_code"), ("code", Said(r, "code")), ("code_verifier", verifier));
        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        return tokens;
    }

    private static Task<JsonElement> RenewAsync(Arrangement foyer, JsonElement tokens) => TokenAsync(foyer, ("grant_type", "refresh_token"), ("refresh_token", tokens.GetProperty("refresh_token").GetString()));
    private static string Access(JsonElement tokens) => tokens.GetProperty("access_token").GetString()!;
    private static string? Error(JsonElement answer) => answer.TryGetProperty("error", out var error) ? error.GetString() : null;

    /// <summary>The front's API, and a part's, which split is in another container.</summary>
    private static async Task<(HttpStatusCode Front, HttpStatusCode Part)> ApiAsync(Arrangement foyer, string token)
    {
        using var http = new Browser(foyer).Http;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var front = await http.GetAsync("/v1/people", Ct);
        using var part = await http.GetAsync("/alpha/v1/meals", Ct);
        return (front.StatusCode, part.StatusCode);
    }

    private static readonly (HttpStatusCode, HttpStatusCode) Good = (HttpStatusCode.OK, HttpStatusCode.OK), Bad = (HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);

    private static async Task<int> RunAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var run = data.CreateCommand(sql);
        return await run.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<T> AskAsync<T>(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var ask = data.CreateCommand(sql);
        return (T)(await ask.ExecuteScalarAsync(Ct))!;
    }

    [Theory]
    [InlineData(false, "http://localhost:{front}")]
    [InlineData(true, "http://localhost:{front}")]
    [InlineData(false, Public)]
    [InlineData(true, Public)]
    public async Task Todays_pages_and_API_work_with_it(bool split, string at)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(at));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        // Begun at a part's page, which split asks for the sign-in from its own container.
        foreach (var page in new[] { "/alpha/plan", "/", "/people", "/settings", "/alpha/notes", "/beta/week" })
        {
            var (path, status, body) = await browser.GoAsync(page);
            Assert.Equal((page, HttpStatusCode.OK), (path, status));
            Assert.Contains("<html", body, StringComparison.Ordinal);
        }

        Assert.Contains("Alex", (await browser.GoAsync("/people")).Body, StringComparison.Ordinal);
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.kept_sign_ins"));
        Assert.Equal(Good, await ApiAsync(foyer, Access(await TokensAsync(foyer, browser))));

        // Out of Foyer, and of the account in this browser. There's nowhere to sign in again yet.
        var form = (await browser.GoAsync("/people")).Body.Split("name=\"__RequestVerificationToken\" value=\"")[1].Split('"')[0];
        using var left = await browser.Http.PostAsync("/signout", new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", form)]), Ct);
        Assert.Equal((HttpStatusCode.Redirect, "/"), (left.StatusCode, left.Headers.Location!.OriginalString));
        Assert.DoesNotContain(AccountSessions.Cookie, browser.Jar.Keys);
        Assert.Equal("/sign-in", (await browser.GoAsync("/")).Path);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.sessions WHERE ended_at IS NULL"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Staying_signed_in_asks_whether_the_session_still_stands(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public, "--Auth:AskedAgainAfter=00:00:04"));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        Assert.Equal("/alpha/plan", (await browser.GoAsync("/alpha/plan")).Path);
        await Task.Delay(TimeSpan.FromSeconds(4.5), Ct);
        // Many at once, of both containers, with the one old cookie.
        var all = await Task.WhenAll(Enumerable.Range(0, 10).Select(n => browser.Http.GetAsync(n % 2 == 0 ? "/" : "/alpha/plan", Ct)));
        Assert.All(all, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.kept_sign_ins WHERE used_at > started_at + interval '3 seconds'"));

        await RunAsync(foyer.Database, "UPDATE accounts.sessions SET ended_at = now()");
        await Task.Delay(TimeSpan.FromSeconds(4.5), Ct);
        Assert.Equal("/sign-in", (await browser.GoAsync("/alpha/plan")).Path);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM home.kept_sign_ins"));
    }

    [Fact]
    public async Task What_a_token_says_and_what_it_doesnt()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var alex = await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex");
        var tokens = await TokensAsync(foyer, await BrowserOfAsync(foyer, alex));
        var access = new JsonWebToken(Access(tokens));
        Assert.Equal((alex.Subject, Public + "/", "foyer-api", "Alex"), (access.Subject, access.Issuer, access.Audiences.Single(), access.GetClaim("name").Value));
        Assert.InRange(access.ValidTo - access.IssuedAt, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(11));
        Assert.Equal(["hwk", "user"], access.Claims.Where(c => c.Type == "amr").Select(c => c.Value).Order());
        foreach (var token in new[] { access, new JsonWebToken(tokens.GetProperty("id_token").GetString()) })
        {
            Assert.NotEqual(0, token.GetPayloadValue<long>("auth_time"));
            Assert.Equal(32, token.GetClaim("sid").Value.Length);
            Assert.DoesNotContain(token.Claims, c => c.Type is "preferred_username" or "role" or "roles" or Roles.ClaimType or "email");
            Assert.DoesNotContain(alex.Id.ToString(), token.EncodedPayload);
        }

        // Nothing in the tables signs or renews anything.
        var everything = await AccountTests.EverythingAsync(foyer.Database);
        Assert.Contains(alex.Subject, everything);
        foreach (var secret in new[] { Access(tokens), tokens.GetProperty("refresh_token").GetString()!, "BEGIN PRIVATE", "MIGHAgEAMBMGByqGSM49" }) Assert.DoesNotContain(secret, everything);
        // And no row for a token that's only ever checked by its signature.
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.tokens"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_key_changes_while_everyone_is_using_it(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public, "--Auth:AskedAgainAfter=00:00:02"));
        var (alex, wrong, done, kids) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult), new ConcurrentBag<string>(), 0, new ConcurrentDictionary<string, int>());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var people = Enumerable.Range(0, 8).Select(async n =>
        {
            var browser = await BrowserOfAsync(foyer, alex);
            var tokens = await TokensAsync(foyer, browser);
            await browser.GoAsync("/");
            while (!stop.IsCancellationRequested)
            {
                tokens = await RenewAsync(foyer, tokens);
                if (Error(tokens) is { } error) { wrong.Add(error); return; }
                kids.AddOrUpdate(new JsonWebToken(Access(tokens)).Kid, 1, (_, c) => c + 1);
                if (await ApiAsync(foyer, Access(tokens)) is var got && got != Good) wrong.Add(got.ToString());
                using var page = await browser.Http.GetAsync(n % 2 == 0 ? "/" : "/alpha/plan", Ct);
                if (page.StatusCode != HttpStatusCode.OK) wrong.Add($"{page.StatusCode} {page.Headers.Location}");
                Interlocked.Increment(ref done);
            }
        }).ToList();
        async Task Until(string sql)
        {
            for (var n = 0; !await AskAsync<bool>(foyer.Database, sql); n++) { Assert.True(n < 100, sql); await Task.Delay(100, Ct); }
            await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        }

        // The key is there before the first of them has renewed anything with it, and on a busy machine long before.
        async Task UsedAsync() { for (var n = 0; kids.IsEmpty; n++) { Assert.True(n < 300 && wrong.IsEmpty, string.Join(", ", wrong)); await Task.Delay(100, Ct); } }

        await Until("SELECT count(*) = 1 FROM accounts.signing_keys");
        await UsedAsync();
        var first = Assert.Single(kids).Key;
        // Ninety days are nearly over: the next is made and shown, and not used.
        await RunAsync(foyer.Database, "UPDATE accounts.signing_keys SET used_from = used_from - interval '89 days 1 hour'");
        await Until("SELECT count(*) = 2 FROM accounts.signing_keys");
        Assert.Equal(first, Assert.Single(kids).Key);
        Assert.True(await AskAsync<bool>(foyer.Database, "SELECT max(used_from) BETWEEN now() + interval '23 hours' AND now() + interval '25 hours' FROM accounts.signing_keys"));
        // The day is over.
        await RunAsync(foyer.Database, "UPDATE accounts.signing_keys SET used_from = now() WHERE used_from > now()");
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        Assert.Equal(2, kids.Count);
        kids.Clear();
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        await UsedAsync();
        Assert.NotEqual(first, Assert.Single(kids).Key);
        // And two weeks after it: the old one is gone.
        await RunAsync(foyer.Database, "UPDATE accounts.signing_keys SET used_from = now() - interval '14 days 1 minute' WHERE used_from > now() - interval '1 day'");
        await Until("SELECT count(*) = 1 FROM accounts.signing_keys");
        await stop.CancelAsync();
        await Task.WhenAll(people);
        Assert.Empty(wrong);
        Assert.True(done > 40, $"Only {done}.");
        // All of that on the one connection.
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND application_name = 'foyer-accounts'"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task New_keys_end_everything_that_was_signed_with_the_old(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public, "--Auth:AskedAgainAfter=00:00:04"));
        var alex = await AddAsync(foyer, "Alex", MembershipEntity.Adult);
        var browser = await BrowserOfAsync(foyer, alex);
        await browser.GoAsync("/");
        var before = await TokensAsync(foyer, browser);
        Assert.Equal(Good, await ApiAsync(foyer, Access(before)));
        await using var said = new StringWriter();
        Assert.Equal(0, await InAsync(foyer, s => FoyerCommand.NewKeysAsync(s, said, Ct)));
        await Task.Delay(TimeSpan.FromSeconds(4.5), Ct);

        Assert.Equal("invalid_grant", Error(await RenewAsync(foyer, before)));
        Assert.Equal("/sign-in", (await browser.GoAsync("/")).Path);
        // A token by the new key is known at once, in each container, and then the old key isn't.
        var after = await TokensAsync(foyer, await BrowserOfAsync(foyer, alex));
        Assert.NotEqual(new JsonWebToken(Access(before)).Kid, new JsonWebToken(Access(after)).Kid);
        Assert.Equal(Good, await ApiAsync(foyer, Access(after)));
        Assert.Equal(Bad, await ApiAsync(foyer, Access(before)));
    }

    [Fact]
    public async Task A_code_used_twice_ends_what_it_gave()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var (verifier, challenge) = Proof();
        using var r = await AuthorizeAsync(foyer, browser, challenge);
        (string, string?)[] with = [("grant_type", "authorization_code"), ("code", Said(r, "code")), ("code_verifier", verifier)];
        // All at once: one gets something.
        var all = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => TokenAsync(foyer, with)));
        var tokens = Assert.Single(all, a => Error(a) is null);
        Assert.Equal("invalid_grant", Error(await TokenAsync(foyer, with)));
        Assert.Equal("invalid_grant", Error(await RenewAsync(foyer, tokens)));
    }

    [Fact]
    public async Task A_refresh_token_used_again_later_ends_them_all()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var first = await TokensAsync(foyer, browser);
        var second = await RenewAsync(foyer, first);
        Assert.Null(Error(second));
        // The answer was lost, and it's asked once more.
        Assert.Null(Error(await RenewAsync(foyer, first)));
        await RunAsync(foyer.Database, "UPDATE accounts.tokens SET redemption_date = redemption_date - interval '3 minutes' WHERE redemption_date IS NOT NULL");
        Assert.Equal("invalid_grant", Error(await RenewAsync(foyer, first)));
        Assert.Equal("invalid_grant", Error(await RenewAsync(foyer, second)));
    }

    [Fact]
    public async Task Whats_over_is_cleared_as_somebody_signs_in()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var alex = await AddAsync(foyer, "Alex", MembershipEntity.Adult);
        var still = await TokensAsync(foyer, await BrowserOfAsync(foyer, alex));
        // Somebody else's from two months ago, all over.
        await TokensAsync(foyer, await BrowserOfAsync(foyer, await AddAsync(foyer, "Sam", MembershipEntity.Adult)));
        await RunAsync(foyer.Database, $"UPDATE accounts.sessions s SET ends_at = now() - interval '31 days' FROM accounts.accounts a WHERE a.id = s.account_id AND a.subject <> '{alex.Subject}'");
        await RunAsync(foyer.Database, $"UPDATE accounts.tokens SET creation_date = now() - interval '60 days', expiration_date = now() - interval '31 days' WHERE subject <> '{alex.Subject}'");
        await RunAsync(foyer.Database, $"UPDATE accounts.authorizations SET creation_date = now() - interval '60 days' WHERE subject <> '{alex.Subject}'");
        // A Foyer that was just started clears up at its first.
        await using var later = await Arrangement.StartOnAsync(foyer.Database, services, false, null, null, null, Own(Public));
        // Its keys are its own here, as each of these has a folder for them, so this one signs in afresh.
        await TokensAsync(later, await BrowserOfAsync(later, alex));
        foreach (var table in new[] { "tokens", "authorizations" }) Assert.Equal(0L, await AskAsync<long>(foyer.Database, $"SELECT count(*) FROM accounts.{table} WHERE subject <> '{alex.Subject}'"));
        Assert.Equal(2L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.sessions"));
        Assert.NotNull(Access(still));
        // And it couldn't read the key that was there, so there's one of its own.
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.signing_keys"));
    }

    [Fact]
    public async Task Whats_asked_wrongly_gets_no_code()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var (_, challenge) = Proof();
        // Nobody is sent to an address that isn't Foyer's, whatever is wrong besides.
        foreach (var wrong in new (string, string?)[] { ("redirect_uri", "https://evil.example/signin-oidc"), ("redirect_uri", Public + "/signin-oidc/"), ("redirect_uri", Public + "/signin-oidc?x=1"), ("redirect_uri", Public + ":8443/signin-oidc"),
            ("redirect_uri", "http://foyer.home.example/signin-oidc"), ("redirect_uri", null), ("client_id", "somebody-else"), ("client_id", null) })
        {
            using var r = await AuthorizeAsync(foyer, browser, challenge, wrong);
            Assert.Equal((wrong, HttpStatusCode.BadRequest), (wrong, r.StatusCode));
        }

        foreach (var wrong in new (string, string?)[] { ("code_challenge", null), ("code_challenge_method", "plain"), ("code_challenge_method", null), ("response_type", "token"), ("response_type", "id_token"), ("response_type", "code id_token"), ("scope", "openid everything"), ("prompt", "login"), ("max_age", "0") })
        {
            await Task.Delay(wrong.Item1 == "max_age" ? 1100 : 0, Ct);
            using var r = await AuthorizeAsync(foyer, browser, challenge, wrong);
            Assert.True(Said(r, "code") is null && Said(r, "access_token") is null && (r.StatusCode == HttpStatusCode.BadRequest || r.Headers.Location!.OriginalString.StartsWith(Public + "/signin-oidc?error=", StringComparison.Ordinal)
                || (wrong.Item1 is "prompt" or "max_age" && r.Headers.Location!.OriginalString is var to && to.StartsWith("/sign-in?to=%2Fconnect%2Fauthorize", StringComparison.Ordinal) && to.EndsWith("&again=1", StringComparison.Ordinal) && !to.Contains("prompt", StringComparison.Ordinal))), $"{wrong}: {r.StatusCode} {r.Headers.Location}");
        }

        using var stranger = await AuthorizeAsync(foyer, new Browser(foyer), challenge);
        Assert.StartsWith("/sign-in?to=%2Fconnect%2Fauthorize%3Fclient_id%3Dfoyer-web", stranger.Headers.Location!.OriginalString, StringComparison.Ordinal);
        using var quiet = await AuthorizeAsync(foyer, new Browser(foyer), challenge, ("prompt", "none"));
        Assert.Equal("login_required", Said(quiet, "error"));

        // A picture on another site's page.
        using var picture = new HttpRequestMessage(HttpMethod.Get, "/connect/authorize?client_id=foyer-web") { Headers = { { "Sec-Fetch-Dest", "image" }, { "Sec-Fetch-Mode", "no-cors" } } };
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.Http.SendAsync(picture, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_code_is_for_Foyer_and_for_whoever_asked()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var old = foyer.Front.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("foyer.accounts.foyer-itself.v1");
        foreach (var (key, value, error) in new (string, string?, string)[]
        {
            ("client_secret", "guess", "invalid_client"), ("client_secret", null, "invalid_client"), ("client_secret", foyer.Front.Services.GetRequiredService<OwnCall>().Word(), "invalid_client"),
            ("client_secret", Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Protect(old, DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)), "invalid_client"),
            ("client_id", "somebody-else", "invalid_client"), ("redirect_uri", "https://evil.example/signin-oidc", "invalid_grant"), ("code_verifier", Proof().Verifier, "invalid_grant"), ("code_verifier", null, "invalid_request"), ("code", "made-up", "invalid_grant"),
            ("grant_type", "password", "unsupported_grant_type"), ("grant_type", "client_credentials", "unsupported_grant_type"),
        })
        {
            var (verifier, challenge) = Proof();
            using var r = await AuthorizeAsync(foyer, browser, challenge);
            var answer = await TokenAsync(foyer, ("grant_type", "authorization_code"), ("code", Said(r, "code")), ("code_verifier", verifier), (key, value));
            Assert.Equal((key, value, error), (key, value, Error(answer)));
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task The_API_takes_no_other_token(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var alex = await AddAsync(foyer, "Alex", MembershipEntity.Adult);
        var tokens = await TokensAsync(foyer, await BrowserOfAsync(foyer, alex));
        Assert.Equal(Good, await ApiAsync(foyer, Access(tokens)));
        // For somebody else: what says who signed in, and one that wasn't asked for with Foyer's scope.
        Assert.Equal(Bad, await ApiAsync(foyer, tokens.GetProperty("id_token").GetString()!));
        Assert.Equal(Bad, await ApiAsync(foyer, Access(await TokensAsync(foyer, await BrowserOfAsync(foyer, alex), "openid profile"))));
        Assert.Equal(Bad, await ApiAsync(foyer, tokens.GetProperty("refresh_token").GetString()!));

        // Made by somebody else, saying all the same things: by the name of Foyer's key, by one of its own, and with no signature at all.
        var real = new JsonWebToken(Access(tokens));
        using var theirs = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string Forged(string key, string issuer, string audience) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(5), Claims = new Dictionary<string, object> { ["sub"] = alex.Subject, ["scope"] = "foyer", ["client_id"] = "foyer-web", ["roles"] = "adult" },
            SigningCredentials = new(new ECDsaSecurityKey(theirs) { KeyId = key }, SecurityAlgorithms.EcdsaSha256),
        });
        Assert.Equal(Bad, await ApiAsync(foyer, Forged(real.Kid, real.Issuer, "foyer-api")));
        Assert.Equal(Bad, await ApiAsync(foyer, Forged("another", real.Issuer, "foyer-api")));
        Assert.Equal(Bad, await ApiAsync(foyer, Base64UrlEncoder.Encode("""{"alg":"none"}""") + "." + real.EncodedPayload + "."));

        // The home's own key, for another audience or from another issuer, as another home's would be.
        var keys = foyer.Front.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIddict.Server.OpenIddictServerOptions>>().CurrentValue.SigningCredentials[0];
        string Signed(string issuer, string audience) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(5), Claims = new Dictionary<string, object> { ["sub"] = alex.Subject, ["scope"] = "foyer", ["client_id"] = "foyer-web" }, SigningCredentials = keys,
        });
        Assert.Equal(Good, await ApiAsync(foyer, Signed(real.Issuer, "foyer-api")));
        Assert.Equal(Bad, await ApiAsync(foyer, Signed(real.Issuer, "another-home")));
        Assert.Equal(Bad, await ApiAsync(foyer, Signed("https://other.home.example/", "foyer-api")));
    }

    /// <summary>No token says adult or child: the home does, and what it says now.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task The_home_says_who_is_an_adult(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var (alex, robin, guest, nobody) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult), await AddAsync(foyer, "Robin", MembershipEntity.Child), await AddAsync(foyer, "Gale", MembershipEntity.Guest), await AddAsync(foyer, "Nobody", null));
        Assert.Equal("/denied", (await (await BrowserOfAsync(foyer, guest)).GoAsync("/")).Path);
        Assert.Equal("/denied", (await (await BrowserOfAsync(foyer, nobody)).GoAsync("/")).Path);
        var child = Access(await TokensAsync(foyer, await BrowserOfAsync(foyer, robin)));
        Assert.Equal(Good, await ApiAsync(foyer, child));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), await ApiAsync(foyer, Access(await TokensAsync(foyer, await BrowserOfAsync(foyer, guest)))));
        // Gone from the home, a token from a minute ago is good for nothing.
        var adult = Access(await TokensAsync(foyer, await BrowserOfAsync(foyer, alex)));
        Assert.Equal(Good, await ApiAsync(foyer, adult));
        await RunAsync(foyer.Database, "UPDATE home.memberships SET ends_on = current_date - 3 WHERE kind = 1");
        await Task.Delay(1100, Ct);
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), await ApiAsync(foyer, adult));
    }

    private static Task<string> KindsAsync(Arrangement foyer, string name) =>
        AskAsync<string>(foyer.Database, $"SELECT m.kind || ' ' || p.role || ' ' || coalesce(p.signed_in_as_adult::text, '-') FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.name = '{name}'");

    private static async Task<HttpStatusCode> SayRoleAsync(Arrangement foyer, string token, string name, string role)
    {
        using var http = new Browser(foyer).Http;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var id = await AskAsync<Guid>(foyer.Database, $"SELECT id FROM home.people WHERE name = '{name}'");
        using var said = await http.PutAsync("/v1/people/" + id, new StringContent(JsonSerializer.Serialize(new { name, role = "HOUSEHOLD_ROLE_" + role, colour = 3 }), Encoding.UTF8, "application/json"), Ct);
        return said.StatusCode;
    }

    /// <summary>No token says it, so what an adult says has to hold: in what they may open, when they're saved again, as Foyer starts, and against a request of theirs that was already under way.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task An_adult_made_a_child_stays_one(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var (alex, sam) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult), await AddAsync(foyer, "Sam", MembershipEntity.Adult));
        var (alexs, sams) = (await BrowserOfAsync(foyer, alex), await BrowserOfAsync(foyer, sam));
        var (mine, theirs) = (Access(await TokensAsync(foyer, alexs)), Access(await TokensAsync(foyer, sams)));
        foreach (var who in new[] { alexs, sams }) Assert.Equal(("/people/new", HttpStatusCode.OK), (await who.GoAsync("/people/new")) is var (p, s, _) ? (p, s) : default);
        Assert.Equal("1 1 true", await KindsAsync(foyer, "Sam"));

        Assert.Equal(HttpStatusCode.OK, await SayRoleAsync(foyer, mine, "Sam", "CHILD"));
        Assert.Equal("2 2 false", await KindsAsync(foyer, "Sam"));
        // One of Sam's own that began while they were an adult.
        await InAsync(foyer, async s => await s.GetRequiredService<Foyer.Host.Home.PersonDirectory>().FindAsync(new Foyer.Host.Home.SignIn(sam.Subject, "Sam", true) { Issuer = Public + "/" }, false, Ct));
        Assert.Equal("2 2 false", await KindsAsync(foyer, "Sam"));
        await Task.Delay(1100, Ct);
        Assert.Equal("/denied", (await sams.GoAsync("/people/new")).Path);
        Assert.Equal(HttpStatusCode.Forbidden, await SayRoleAsync(foyer, theirs, "Sam", "ADULT"));
        // Saved again, with nothing said of it.
        Assert.Equal(HttpStatusCode.OK, await SayRoleAsync(foyer, mine, "Sam", "CHILD"));
        Assert.Equal("2 2 false", await KindsAsync(foyer, "Sam"));
        await using (await Arrangement.StartOnAsync(foyer.Database, services, false, null, null, null, Own(Public))) Assert.Equal("2 2 false", await KindsAsync(foyer, "Sam"));

        // The only adult left stays one.
        Assert.Equal(HttpStatusCode.BadRequest, await SayRoleAsync(foyer, mine, "Alex", "CHILD"));
        Assert.StartsWith("1 1", await KindsAsync(foyer, "Alex"), StringComparison.Ordinal);
        // And back.
        Assert.Equal(HttpStatusCode.OK, await SayRoleAsync(foyer, mine, "Sam", "ADULT"));
        await Task.Delay(1100, Ct);
        Assert.Equal("/people/new", (await sams.GoAsync("/people/new")).Path);
        Assert.Equal("1 1 true", await KindsAsync(foyer, "Sam"));
    }

    /// <summary>The browser's cookie was made while they were an adult, and lasts for days.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_the_home_took_away_is_gone_from_a_browser_too(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        foreach (var page in new[] { "/people/new", "/alpha/plan", "/beta/week" }) Assert.Equal(page, (await browser.GoAsync(page)).Path);
        await RunAsync(foyer.Database, "UPDATE home.memberships SET kind = 2");
        await Task.Delay(1100, Ct);
        Assert.Equal(("/denied", "/alpha/plan"), ((await browser.GoAsync("/people/new")).Path, (await browser.GoAsync("/alpha/plan")).Path));
        await RunAsync(foyer.Database, "UPDATE home.memberships SET ends_on = current_date - 3");
        await Task.Delay(1100, Ct);
        foreach (var page in new[] { "/people/new", "/alpha/plan", "/beta/week" }) Assert.Equal((page, "/denied"), (page, (await browser.GoAsync(page)).Path));
    }

    /// <summary>Foyer's own cookie can be over before the account's is. Signing out must still be that, and not a way back in.</summary>
    [Fact]
    public async Task Signing_out_works_when_Foyers_own_cookie_is_gone()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = await BrowserOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult));
        var form = (await browser.GoAsync("/people")).Body.Split("name=\"__RequestVerificationToken\" value=\"")[1].Split('"')[0];
        foreach (var cookie in browser.Jar.Keys.Where(k => k.StartsWith("__Host-foyer.session", StringComparison.Ordinal)).ToList()) browser.Jar.TryRemove(cookie, out _);
        async Task<(HttpStatusCode, string?)> OutAsync(string? origin, string? from)
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/signout") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", form)]) };
            if (origin is not null) post.Headers.TryAddWithoutValidation("Origin", origin);
            if (from is not null) post.Headers.TryAddWithoutValidation("Sec-Fetch-Site", from);
            using var answer = await browser.Http.SendAsync(post, Ct);
            return (answer.StatusCode, answer.Headers.Location?.OriginalString);
        }

        // Another site can't do it to them, nor can whoever doesn't say where it's from.
        foreach (var (origin, from) in new (string?, string?)[] { ("https://evil.example", "cross-site"), ("https://other.home.example", "same-site"), ("null", "cross-site"), ("https://evil.example", null), (null, null) })
            Assert.Equal((origin, HttpStatusCode.BadRequest), (origin, (await OutAsync(origin, from)).Item1));
        Assert.Contains(AccountSessions.Cookie, browser.Jar.Keys);
        Assert.Equal((HttpStatusCode.Redirect, "/"), await OutAsync(Public, "same-origin"));
        Assert.DoesNotContain(AccountSessions.Cookie, browser.Jar.Keys);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.sessions WHERE ended_at IS NULL"));
        Assert.Equal("/sign-in", (await browser.GoAsync("/")).Path);
    }

    [Fact]
    public async Task Who_runs_Foyer_is_a_subject_and_never_a_name()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (alex, sam) = (await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"), await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"));
        async Task<string> Running(Arrangement on, Account who) => (await (await BrowserOfAsync(on, who)).GoAsync("/running")).Path;
        // The same home again, with its files saying who.
        await using var named = await Arrangement.StartOnAsync(foyer.Database, services, false, null, null, null, Own(Public, $"--Foyer:RunBy=sam, {alex.Subject}"));
        Assert.Equal("/running", await Running(named, alex));
        Assert.Equal("/denied", await Running(named, sam));
    }

    /// <summary>A home that has another provider sees nothing of Foyer's own, whether or not the accounts are turned on beside it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task With_another_provider_none_of_it_answers(bool split, bool own)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, own ? ["--Auth:Own=true", "--Auth:PublicUrl=" + Public] : []);
        Assert.Equal(["GET /health/live", "GET /health/ready"], AccountsWhereverTests.Open(foyer.Front).Where(p => p.Contains("/health", StringComparison.Ordinal) || p.Contains("connect", StringComparison.Ordinal) || p.Contains("known", StringComparison.Ordinal)).Select(p => p.StartsWith("GET", StringComparison.Ordinal) ? p : "GET " + p.Trim()));
        var stranger = foyer.NewBrowser();
        foreach (var path in ProviderSetup.Open)
        {
            using var got = await stranger.GetAsync(path, Ct);
            Assert.Equal((path, HttpStatusCode.Redirect), (path, got.StatusCode));
            Assert.StartsWith(services.Issuer + "/authorize", got.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
            using var posted = await stranger.PostAsync(path, new FormUrlEncodedContent([KeyValuePair.Create("grant_type", "authorization_code")]), Ct);
            Assert.NotEqual(HttpStatusCode.OK, posted.StatusCode);
        }

        Assert.Null(foyer.Front.Services.GetService<SigningKeys>());
        Assert.Null(foyer.Front.Services.GetService<OwnProvider>());
        Assert.Null(foyer.Front.Services.GetService<OpenIddict.Abstractions.IOpenIddictApplicationManager>());
        using var alex = await foyer.SignInAsync("alex");
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/alpha/plan", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Turned_on_only_the_named_addresses_are_new(bool split)
    {
        await using var before = await Arrangement.StartAsync(services, split);
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        Assert.Equal([
            "GET /connect/authorize", "GET /sign-in", "GET /sign-in/code", 
            "GET /sign-in/lost", "GET /sign-in/nothing", "GET /sign-in/numbers", "GET /sign-in/other", "GET /sign-in/password",
            "GET /welcome", "GET /welcome/name", "GET /welcome/passkey", "GET /welcome/password", "GET /welcome/password/app", "GET /welcome/password/none", "GET /welcome/password/numbers", "GET /welcome/password/square",
            "POST /connect/token", "POST /sign-in", "POST /sign-in/code", "POST /sign-in/forget", 
            "POST /sign-in/numbers", "POST /sign-in/passkey", "POST /sign-in/password", "POST /signout", "POST /welcome", "POST /welcome/name", "POST /welcome/passkey",
            "POST /welcome/passkey/ask", "POST /welcome/password", "POST /welcome/password/numbers",
        ], AccountsWhereverTests.Open(foyer.Front).Except(AccountsWhereverTests.Open(before.Front)));
        Assert.Empty(AccountsWhereverTests.Open(before.Front).Except(AccountsWhereverTests.Open(foyer.Front)));
        if (split) Assert.Equal(AccountsWhereverTests.Open(before.Of("alpha")), AccountsWhereverTests.Open(foyer.Of("alpha")));
        // OpenIddict answers by itself, and not as an endpoint. So whatever it could answer is asked too.
        var stranger = new Browser(foyer);
        foreach (var path in new[] { "/connect/introspect", "/connect/revoke", "/connect/userinfo", "/connect/logout", "/connect/endsession", "/connect/device", "/connect/verify", "/connect/par", "/connect", "/.well-known/oauth-authorization-server", "/.well-known/webfinger", "/.well-known/change-password" })
        {
            using var got = await stranger.Http.GetAsync(path, Ct);
            Assert.True(got.StatusCode == HttpStatusCode.Redirect && got.Headers.Location!.AbsolutePath == "/connect/authorize", $"{path}: {got.StatusCode}");
        }

        using var document = JsonDocument.Parse(await stranger.Http.GetStringAsync("/.well-known/openid-configuration", Ct));
        Assert.Equal(["authorization_endpoint", "jwks_uri", "token_endpoint"], document.RootElement.EnumerateObject().Select(p => p.Name).Where(n => n.EndsWith("_endpoint", StringComparison.Ordinal) || n.EndsWith("_uri", StringComparison.Ordinal)).Order());
        using var keys = JsonDocument.Parse(await stranger.Http.GetStringAsync("/.well-known/jwks", Ct));
        Assert.All(keys.RootElement.GetProperty("keys").EnumerateArray(), k => Assert.False(k.TryGetProperty("d", out _)));
    }
}
