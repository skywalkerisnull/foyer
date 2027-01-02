using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Foyer.Host.Accounts;
using Foyer.Tests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>Foyer's own accounts, without pages: what's kept and how, and each way of showing who you are (ADR-0029).</summary>
public sealed class AccountTests(Services services)
{
    private const string Home = "https://foyer.home.example", App = "Authenticator";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The accounts as the front has them, on a database of their own.</summary>
    private sealed class Accounts : IAsyncDisposable
    {
        public required ServiceProvider Services { get; init; }
        public required string Database { get; init; }
        public required Clock Clock { get; init; }

        /// <summary>What happens once Identity has found an answer good, and before Foyer has written anything down.</summary>
        public Func<Task>? Meanwhile { get; set; }

        public static async Task<Accounts> StartAsync(Services services)
        {
            var (database, clock) = (await services.NewDatabaseAsync(), new Clock());
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:foyer"] = database, ["Auth:Own"] = "true", ["Auth:PublicUrl"] = Home }).Build();
            var all = new ServiceCollection().AddLogging().AddSingleton<TimeProvider>(clock).AddSingleton<IConfiguration>(configuration).AddSingleton(_ => NpgsqlDataSource.Create(database)).AddHttpContextAccessor();
            all.AddDataProtection().UseEphemeralDataProtectionProvider();
            all.AddAccounts(configuration);
            Accounts? made = null;
            all.AddScoped<IPasskeyHandler<Account>>(s => new Interrupted(ActivatorUtilities.CreateInstance<PasskeyHandler<Account>>(s), () => made!.Meanwhile?.Invoke() ?? Task.CompletedTask));
            var built = all.BuildServiceProvider(validateScopes: true);
            await ModuleDatabase.MigrateAsync<AccountsDbContext>(built, Ct);
            return made = new() { Services = built, Database = database, Clock = clock };
        }

        private sealed class Interrupted(IPasskeyHandler<Account> real, Func<Task> meanwhile) : IPasskeyHandler<Account>
        {
            public Task<PasskeyCreationOptionsResult> MakeCreationOptionsAsync(PasskeyUserEntity userEntity, HttpContext httpContext) => real.MakeCreationOptionsAsync(userEntity, httpContext);
            public Task<PasskeyRequestOptionsResult> MakeRequestOptionsAsync(Account? user, HttpContext httpContext) => real.MakeRequestOptionsAsync(user, httpContext);
            public Task<PasskeyAttestationResult> PerformAttestationAsync(PasskeyAttestationContext context) => real.PerformAttestationAsync(context);

            public async Task<PasskeyAssertionResult<Account>> PerformAssertionAsync(PasskeyAssertionContext context)
            {
                var result = await real.PerformAssertionAsync(context);
                await meanwhile();
                return result;
            }
        }

        /// <summary>As one request has them.</summary>
        public async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> work)
        {
            await using var scope = Services.CreateAsyncScope();
            return await work(scope.ServiceProvider);
        }

        public async Task<Account> AddAsync(string name = "Alex", string? username = null, string? password = null) => await InAsync(async s =>
        {
            var accounts = s.GetRequiredService<AccountManager>();
            var account = accounts.New(name, username);
            var made = password is null ? await accounts.CreateAsync(account) : await accounts.CreateAsync(account, password);
            Assert.True(made.Succeeded, made.ToString());
            return account;
        });

        public Task<Account> FindAsync(Guid id, IServiceProvider s) => s.GetRequiredService<AccountsDbContext>().Accounts.SingleAsync(a => a.Id == id, Ct);

        public async ValueTask DisposeAsync() => await Services.DisposeAsync();
    }

    private sealed class Clock : TimeProvider
    {
        private TimeSpan ahead;
        public void Pass(TimeSpan time) => ahead += time;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + ahead;
    }

    /// <summary>A browser, as far as the cookies of a request go.</summary>
    private sealed class Browser
    {
        public Dictionary<string, string> Jar { get; init; } = [];

        public async Task<T> AskAsync<T>(Accounts accounts, Func<Passkeys, HttpContext, IServiceProvider, Task<T>> what) => await accounts.InAsync(async s =>
        {
            var context = new DefaultHttpContext { RequestServices = s };
            (context.Request.Scheme, context.Request.Host) = ("https", new("foyer.home.example"));
            context.Request.Headers.Cookie = string.Join("; ", Jar.Select(c => $"{c.Key}={c.Value}"));
            var result = await what(s.GetRequiredService<Passkeys>(), context, s);
            foreach (var set in context.Response.Headers.SetCookie)
            {
                Assert.Contains("; secure; samesite=strict; httponly", set, StringComparison.Ordinal);
                var pair = set!.Split(';')[0].Split('=', 2);
                if (pair[1].Length == 0) Jar.Remove(pair[0]); else Jar[pair[0]] = Uri.UnescapeDataString(pair[1]);
            }

            return result;
        });

        public async Task<bool> MakeAsync(Accounts accounts, Account account, MadeUpAuthenticator phone, string origin = Home, bool verified = true)
        {
            var asked = await AskAsync(accounts, (p, c, _) => p.AskToMakeAsync(c, account));
            return await AskAsync(accounts, async (p, c, s) => await p.AddAsync(c, await accounts.FindAsync(account.Id, s), phone.Make(asked, origin, verified), "Phone", Ct));
        }

        public Task<string> AskedAsync(Accounts accounts) => AskAsync(accounts, (p, c, _) => p.AskToSignInAsync(c));
        public async Task<Guid?> AnswerAsync(Accounts accounts, string answer) => (await AskAsync(accounts, (p, c, _) => p.SignInAsync(c, answer, Ct)))?.Id;
    }

    [Fact]
    public async Task A_made_up_authenticator_signs_in()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, phone, browser) = (await accounts.AddAsync(), new MadeUpAuthenticator("foyer.home.example"), new Browser());
        Assert.True(await browser.MakeAsync(accounts, alex, phone));
        // In another browser, by nothing but the passkey.
        var other = new Browser();
        var asked = await other.AskedAsync(accounts);
        Assert.DoesNotContain("Alex", asked);
        Assert.DoesNotContain(alex.Id.ToString(), asked);
        Assert.Equal(alex.Id, await other.AnswerAsync(accounts, phone.Answer(asked, Home)));
        Assert.NotNull(await accounts.InAsync(s => s.GetRequiredService<AccountsDbContext>().Passkeys.Select(p => p.UsedAt).SingleAsync(Ct)));
    }

    [Fact]
    public async Task What_a_passkey_mustnt_get_away_with()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, phone, browser) = (await accounts.AddAsync(), new MadeUpAuthenticator("foyer.home.example"), new Browser());
        // Made on a page that isn't Foyer's, one under its name, or without a finger.
        Assert.False(await browser.MakeAsync(accounts, alex, new("foyer.home.example"), "https://evil.example"));
        Assert.False(await browser.MakeAsync(accounts, alex, new("foyer.home.example"), "https://under.foyer.home.example"));
        Assert.False(await browser.MakeAsync(accounts, alex, new("foyer.home.example"), verified: false));
        Assert.False(await browser.MakeAsync(accounts, alex, new("other.example")));
        Assert.True(await browser.MakeAsync(accounts, alex, phone));

        async Task<Guid?> Try(Func<string, string> answer)
        {
            var one = new Browser();
            return await one.AnswerAsync(accounts, answer(await one.AskedAsync(accounts)));
        }

        Assert.Equal(alex.Id, await Try(a => phone.Answer(a, Home)));
        Assert.Null(await Try(a => phone.Answer(a, "https://evil.example")));
        Assert.Null(await Try(a => phone.Answer(a, "https://under.foyer.home.example")));
        Assert.Null(await Try(a => phone.Answer(a, "http://foyer.home.example")));
        Assert.Null(await Try(a => phone.Answer(a, Home, verified: false)));
        Assert.Null(await Try(a => phone.Answer(a, Home, badSignature: true)));
        Assert.Null(await Try(_ => "{}"));
        Assert.Null(await Try(_ => "not json"));
        // One nobody has added here.
        var stranger = new MadeUpAuthenticator("foyer.home.example");
        stranger.Make(await new Browser().AskAsync(accounts, (p, c, _) => p.AskToMakeAsync(c, alex)), Home);
        Assert.Null(await Try(a => stranger.Answer(a, Home)));
        // The answer to another browser's question, and to none.
        var theirs = await new Browser().AskedAsync(accounts);
        Assert.Null(await Try(_ => phone.Answer(theirs, Home)));
        Assert.Null(await new Browser().AnswerAsync(accounts, phone.Answer(theirs, Home)));
    }

    [Fact]
    public async Task An_answer_is_good_once_and_not_for_long()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, phone, browser) = (await accounts.AddAsync(), new MadeUpAuthenticator("foyer.home.example"), new Browser());
        Assert.True(await browser.MakeAsync(accounts, alex, phone));
        var asked = await browser.AskedAsync(accounts);
        // Whoever copied the browser's cookie and the answer: by itself Identity would let them in again.
        var copies = Enumerable.Range(0, 6).Select(_ => new Browser { Jar = new(browser.Jar) }).ToList();
        var answer = phone.Answer(asked, Home);
        var got = await Task.WhenAll(copies.Select(c => c.AnswerAsync(accounts, answer)));
        Assert.Equal([alex.Id], got.OfType<Guid>());

        var late = phone.Answer(await browser.AskedAsync(accounts), Home);
        accounts.Clock.Pass(TimeSpan.FromMinutes(7));
        Assert.Null(await browser.AnswerAsync(accounts, late));
    }

    [Fact]
    public async Task A_passkey_is_for_the_account_it_was_asked_for_and_there_are_ten_at_most()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, sam, browser) = (await accounts.AddAsync(), await accounts.AddAsync("Sam"), new Browser());
        var asked = await browser.AskAsync(accounts, (p, c, _) => p.AskToMakeAsync(c, alex));
        Assert.False(await browser.AskAsync(accounts, async (p, c, s) => await p.AddAsync(c, await accounts.FindAsync(sam.Id, s), new MadeUpAuthenticator("foyer.home.example").Make(asked, Home), null, Ct)));
        for (var n = 0; n < Passkeys.Most - 1; n++) Assert.True(await new Browser().MakeAsync(accounts, alex, new("foyer.home.example")));
        // Two at once for the last place.
        var two = await Task.WhenAll(new Browser().MakeAsync(accounts, alex, new("foyer.home.example")), new Browser().MakeAsync(accounts, alex, new("foyer.home.example")));
        Assert.Single(two, made => made);
        Assert.Equal(Passkeys.Most, await accounts.InAsync(s => s.GetRequiredService<AccountsDbContext>().Passkeys.CountAsync(p => p.AccountId == alex.Id, Ct)));
        // One that's somebody's can't be another's too.
        var phone = new MadeUpAuthenticator("foyer.home.example");
        Assert.True(await new Browser().MakeAsync(accounts, sam, phone));
        var jo = await accounts.AddAsync("Jo");
        Assert.False(await new Browser().MakeAsync(accounts, jo, phone));
    }

    /// <summary>Identity keeps both in one cookie, so that each overwrote the other (an open issue of theirs).</summary>
    [Fact]
    public async Task Making_one_and_signing_in_with_one_dont_get_in_each_others_way()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, phone, second, browser) = (await accounts.AddAsync(), new MadeUpAuthenticator("foyer.home.example"), new MadeUpAuthenticator("foyer.home.example"), new Browser());
        Assert.True(await browser.MakeAsync(accounts, alex, phone));
        var making = await browser.AskAsync(accounts, (p, c, _) => p.AskToMakeAsync(c, alex));
        var signing = await browser.AskedAsync(accounts);
        Assert.True(await browser.AskAsync(accounts, async (p, c, s) => await p.AddAsync(c, await accounts.FindAsync(alex.Id, s), second.Make(making, Home), null, Ct)));
        Assert.Equal(alex.Id, await browser.AnswerAsync(accounts, phone.Answer(signing, Home)));
        Assert.DoesNotContain(browser.Jar.Keys, k => k.StartsWith("Identity.", StringComparison.Ordinal));
    }

    /// <summary>A stolen phone is signing in at the moment its passkey is taken off the account.</summary>
    [Fact]
    public async Task A_passkey_removed_while_its_used_stays_removed()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, phone, browser) = (await accounts.AddAsync(), new MadeUpAuthenticator("foyer.home.example"), new Browser());
        Assert.True(await browser.MakeAsync(accounts, alex, phone));
        accounts.Meanwhile = () => RunAsync(accounts.Database, "DELETE FROM accounts.passkeys");
        Assert.Null(await browser.AnswerAsync(accounts, phone.Answer(await browser.AskedAsync(accounts), Home)));
        Assert.DoesNotContain("Phone", await EverythingAsync(accounts.Database));
    }

    /// <summary>Two sign in with it at once, and the one that counted less is written last.</summary>
    [Fact]
    public async Task How_often_a_passkey_was_used_never_goes_back()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, phone, browser) = (await accounts.AddAsync(), new MadeUpAuthenticator("foyer.home.example"), new Browser());
        Assert.True(await browser.MakeAsync(accounts, alex, phone));
        Task<long> Count() => accounts.InAsync(s => s.GetRequiredService<AccountsDbContext>().Passkeys.Select(p => p.SignCount).SingleAsync(Ct));
        Assert.Equal(alex.Id, await browser.AnswerAsync(accounts, phone.Answer(await browser.AskedAsync(accounts), Home, count: 3)));
        Assert.Equal(3, await Count());
        accounts.Meanwhile = () => RunAsync(accounts.Database, "UPDATE accounts.passkeys SET sign_count = 7");
        Assert.Null(await browser.AnswerAsync(accounts, phone.Answer(await browser.AskedAsync(accounts), Home, count: 5)));
        Assert.Equal(7, await Count());
    }

    /// <summary>An account that was only looked at isn't followed, so nothing would be saved of it: that mustn't be called done.</summary>
    [Fact]
    public async Task A_change_that_would_be_lost_is_never_called_done()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var alex = await accounts.AddAsync("Alex", "alex", "a long enough sentence");
        await accounts.InAsync(async s =>
        {
            var (manager, looked) = (s.GetRequiredService<AccountManager>(), await s.GetRequiredService<AccountsDbContext>().Accounts.AsNoTracking().SingleAsync(Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ChangePasswordAsync(looked, "a long enough sentence", "another sentence, as long"));
            return 0;
        });
        await accounts.InAsync(async s =>
        {
            var (manager, followed) = (s.GetRequiredService<AccountManager>(), await accounts.FindAsync(alex.Id, s));
            Assert.True((await manager.ChangePasswordAsync(followed, "a long enough sentence", "another sentence, as long")).Succeeded);
            return 0;
        });
        Assert.True(await accounts.InAsync(async s => await s.GetRequiredService<AccountManager>().CheckPasswordAsync(await accounts.FindAsync(alex.Id, s), "another sentence, as long")));
    }

    private static async Task RunAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var run = data.CreateCommand(sql);
        Assert.NotEqual(0, await run.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task An_apps_code_works_once()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var alex = await accounts.AddAsync("Alex", "alex", "a long enough sentence");
        var key = await accounts.InAsync(async s =>
        {
            var (manager, them) = (s.GetRequiredService<AccountManager>(), await accounts.FindAsync(alex.Id, s));
            await manager.ResetAuthenticatorKeyAsync(them);
            return (await manager.GetAuthenticatorKeyAsync(them))!;
        });
        Task<bool> Try(string code) => accounts.InAsync(async s => await s.GetRequiredService<AccountManager>().VerifyTwoFactorTokenAsync(await accounts.FindAsync(alex.Id, s), App, code));
        var now = Code(key, 0);
        var got = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Try(now)));
        Assert.Single(got, good => good);
        Assert.False(await Try(now));
        // The same one, written another way.
        Assert.False(await Try(" " + now));
        Assert.False(await Try("+" + now));
        // The next is another.
        Assert.True(await Try(Code(key, 1)));
        Assert.False(await Try(Code(key, 20)));
        Assert.False(await Try(""));

        // One of somebody else's with the same figures isn't used up by it.
        var sam = await accounts.AddAsync("Sam");
        await accounts.InAsync(async s =>
        {
            var them = await accounts.FindAsync(sam.Id, s);
            await s.GetRequiredService<IUserStore<Account>>().As().SetAuthenticatorKeyAsync(them, key, Ct);
            return await s.GetRequiredService<AccountManager>().UpdateAsync(them);
        });
        Assert.True(await accounts.InAsync(async s => await s.GetRequiredService<AccountManager>().VerifyTwoFactorTokenAsync(await accounts.FindAsync(sam.Id, s), App, now)));
    }

    [Fact]
    public async Task A_recovery_code_works_once_however_its_typed()
    {
        await using var accounts = await Accounts.StartAsync(services);
        var (alex, sam) = (await accounts.AddAsync(), await accounts.AddAsync("Sam"));
        Task<List<string>> New() => accounts.InAsync(async s => (await s.GetRequiredService<AccountManager>().GenerateNewTwoFactorRecoveryCodesAsync(await accounts.FindAsync(alex.Id, s), AccountManager.RecoveryCodes))!.ToList());
        Task<bool> Use(Account who, string code) => accounts.InAsync(async s => (await s.GetRequiredService<AccountManager>().RedeemTwoFactorRecoveryCodeAsync(await accounts.FindAsync(who.Id, s), code)).Succeeded);
        Task<int> Left() => accounts.InAsync(async s => await s.GetRequiredService<AccountManager>().CountRecoveryCodesAsync(await accounts.FindAsync(alex.Id, s)));
        var codes = await New();
        Assert.Equal(AccountManager.RecoveryCodes, codes.Distinct().Count());
        Assert.False(await Use(sam, codes[0]));
        Assert.Single(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Use(alex, codes[0]))), good => good);
        Assert.False(await Use(alex, codes[0]));
        Assert.True(await Use(alex, " " + codes[1].Replace("-", "", StringComparison.Ordinal).ToUpperInvariant().Replace('0', 'O').Replace('1', 'I')));
        Assert.Equal(8, await Left());
        // New ones end the old.
        var again = await New();
        Assert.False(await Use(alex, codes[2]));
        Assert.True(await Use(alex, again[2]));
        Assert.Equal(9, await Left());
    }

    [Fact]
    public async Task A_code_for_the_first_person_works_once_and_for_half_an_hour()
    {
        await using var accounts = await Accounts.StartAsync(services);
        Task<bool> Take(string code, string purpose = OneTimeCodes.First) => accounts.InAsync(s => s.GetRequiredService<OneTimeCodes>().TakeAsync(purpose, code, Ct));
        async Task<(int, string)> Ask()
        {
            await using var said = new StringWriter();
            return (await accounts.InAsync(s => FoyerCommand.FirstCodeAsync(s, said, Ct)), said.ToString());
        }

        var (ok, words) = await Ask();
        var code = words.Split('\n')[0];
        Assert.Equal((0, 19), (ok, code.Length));
        Assert.False(await Take(code, "other"));
        Assert.Single(await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Take(code))), good => good);
        Assert.False(await Take(code));
        Assert.False(await Take("nothing"));

        var (before, after) = ((await Ask()).Item2.Split('\n')[0], (await Ask()).Item2.Split('\n')[0]);
        Assert.False(await Take(before));
        accounts.Clock.Pass(TimeSpan.FromMinutes(31));
        Assert.False(await Take(after));

        // With somebody there, there's no first person to let in.
        await accounts.AddAsync();
        var (no, why) = await Ask();
        Assert.Equal(1, no);
        Assert.StartsWith("Somebody has an account already", why, StringComparison.Ordinal);
    }

    /// <summary>Everything in every table, looked through for each thing that would let whoever reads it in.</summary>
    [Fact]
    public async Task Nothing_in_the_tables_lets_anyone_in()
    {
        await using var accounts = await Accounts.StartAsync(services);
        const string password = "a long enough sentence";
        var alex = await accounts.AddAsync("Alex", "alex", password);
        Assert.True(await new Browser().MakeAsync(accounts, alex, new("foyer.home.example")));
        var (key, codes, first) = await accounts.InAsync(async s =>
        {
            var (manager, them) = (s.GetRequiredService<AccountManager>(), await accounts.FindAsync(alex.Id, s));
            await manager.ResetAuthenticatorKeyAsync(them);
            var secret = (await manager.GetAuthenticatorKeyAsync(them))!;
            Assert.True(await manager.VerifyTwoFactorTokenAsync(them, App, Code(secret, 0)));
            return (secret, (await manager.GenerateNewTwoFactorRecoveryCodesAsync(them, AccountManager.RecoveryCodes))!.ToList(), await s.GetRequiredService<OneTimeCodes>().MakeAsync(OneTimeCodes.First, OneTimeCodes.FirstLasts, Ct));
        });
        var everything = await EverythingAsync(accounts.Database);
        Assert.Contains("Alex", everything);
        foreach (var secret in (string[])[password, key, first, first.Replace("-", "", StringComparison.Ordinal), .. codes, .. codes.Select(c => c.Replace("-", "", StringComparison.Ordinal))])
        {
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
            // Nor as bytes.
            Assert.DoesNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes(secret)), everything, StringComparison.OrdinalIgnoreCase);
        }

        // An app's secret put in another's row is nobody's.
        var sam = await accounts.AddAsync("Sam");
        await accounts.InAsync(async s =>
        {
            var db = s.GetRequiredService<AccountsDbContext>();
            db.AuthenticatorKeys.Add(new() { AccountId = sam.Id, Secret = (await db.AuthenticatorKeys.AsNoTracking().SingleAsync(Ct)).Secret });
            return await db.SaveChangesAsync(Ct);
        });
        Assert.Null(await accounts.InAsync(async s => await s.GetRequiredService<AccountManager>().GetAuthenticatorKeyAsync(await accounts.FindAsync(sam.Id, s))));
    }

    [Fact]
    public async Task A_username_is_one_persons_and_a_password_is_long()
    {
        await using var accounts = await Accounts.StartAsync(services);
        await accounts.AddAsync("Alex", "alex", "a long enough sentence");
        Task<string> Make(string name, string? username, string? password) => accounts.InAsync(async s =>
        {
            var manager = s.GetRequiredService<AccountManager>();
            var made = password is null ? await manager.CreateAsync(manager.New(name, username)) : await manager.CreateAsync(manager.New(name, username), password);
            return string.Join(',', made.Errors.Select(e => e.Code));
        });
        Assert.Equal("DuplicateUserName", await Make("Another", "ALEX", null));
        Assert.Equal("Username", await Make("Sam", "sam@home.example", null));
        Assert.Equal("Username", await Make("Sam", "sam\n", null));
        Assert.Equal("Name", await Make("  ", null, null));
        Assert.Equal("PasswordTooShort", await Make("Sam", "sam", "elevenchars"));
        Assert.Equal("Password", await Make("Sam", "sam", new string('a', 129)));
        // Signing in with a passkey, nobody needs a username, and two may have the same name.
        Assert.Equal("", await Make("Sam", null, null));
        Assert.Equal("", await Make("Sam", null, null));
    }

    /// <summary>Every row of the schema, as PostgreSQL writes it.</summary>
    internal static async Task<string> EverythingAsync(string database)
    {
        await using var data = NpgsqlDataSource.Create(database);
        var tables = new List<string>();
        await using (var which = data.CreateCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'accounts'"))
        await using (var rows = await which.ExecuteReaderAsync(Ct))
            while (await rows.ReadAsync(Ct)) tables.Add(rows.GetString(0));
        Assert.Contains("recovery_codes", tables);
        var all = new StringBuilder();
        foreach (var table in tables)
        {
            await using var read = data.CreateCommand($"SELECT t::text FROM accounts.\"{table}\" t");
            await using var rows = await read.ExecuteReaderAsync(Ct);
            while (await rows.ReadAsync(Ct)) all.AppendLine(rows.GetString(0));
        }

        return all.ToString();
    }

    /// <summary>What an app shows now, or so many half minutes from now (RFC 6238).</summary>
    internal static string Code(string key, int from)
    {
        var (bytes, held, bits) = (new List<byte>(), 0, 0);
        foreach (var c in key)
        {
            (held, bits) = (held << 5 | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c, StringComparison.Ordinal), bits + 5);
            if (bits < 8) continue;
            bits -= 8;
            bytes.Add((byte)(held >> bits));
            held &= (1 << bits) - 1;
        }

        var step = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(step, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) + from);
#pragma warning disable CA5350 // What the apps use.
        var hash = HMACSHA1.HashData(bytes.ToArray(), step);
#pragma warning restore CA5350
        return ((BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & int.MaxValue) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}

file static class Stores
{
    public static IUserAuthenticatorKeyStore<Account> As(this IUserStore<Account> store) => (IUserAuthenticatorKeyStore<Account>)store;
}
