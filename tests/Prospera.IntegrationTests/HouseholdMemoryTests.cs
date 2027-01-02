using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.IntegrationTests;

/// <summary>What is remembered is never shown once anything has changed, whoever changed it and however.</summary>
public sealed class HouseholdMemoryTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly DateOnly Today = new(2026, 12, 26);

    /// <summary>
    /// A row in each table the demo household has nothing in, so that every table can be written to. A table added later that the
    /// household leaves empty needs a line here.
    /// </summary>
    internal static readonly string[] Rows =
    [
        "INSERT INTO start_agains (id, act, at, by_name, by_issuer, by_subject, kept_until, gone_at, accounts, transactions) VALUES (gen_random_uuid(), 'Cleared', now(), 'Alex', 'https://example.test', 'alex', now(), now(), 0, 0)",
        "INSERT INTO owed_openings (from_date, debtor_budget_id, creditor_budget_id, cents) SELECT DATE '2026-11-02', j.id, p.id, 0 FROM budgets j, budgets p WHERE j.person_id IS NULL AND p.person_id IS NOT NULL LIMIT 1",
        "INSERT INTO account_number_keys (id, protected_key) VALUES (999, '\\x00')",
        "INSERT INTO account_numbers (account_id, number_print, key_id) SELECT id, 'example', 999 FROM accounts LIMIT 1",
        "INSERT INTO assistant_agreements (person_id, agreed_at, ends_at) SELECT id, now(), now() + interval '90 days' FROM people LIMIT 1",
        "INSERT INTO bank_categories (name) VALUES ('example')",
        "INSERT INTO budget_accounts (account_id, in_budget) SELECT id, true FROM accounts WHERE kind = 'Savings' LIMIT 1",
        "INSERT INTO import_answers (id, import_id, transaction_id, date, amount_cents, match_text) SELECT gen_random_uuid(), i.id, t.id, t.date, t.amount_cents, t.match_text FROM imports i, transactions t LIMIT 1",
        "INSERT INTO import_files (id, content) VALUES (gen_random_uuid(), '\\x00')",
        "INSERT INTO import_given_ids (transaction_id, import_id, bank_id) SELECT t.id, i.id, 'example' FROM imports i, transactions t LIMIT 1",
        "INSERT INTO import_recognised (import_id, transaction_id) SELECT i.id, t.id FROM imports i, transactions t LIMIT 1",
        "INSERT INTO link_lots (id, at, origin) VALUES (gen_random_uuid(), now(), 'Asked')",
        "INSERT INTO payment_answers (transaction_id, answer) SELECT id, 'OneOff' FROM transactions LIMIT 1",
        "INSERT INTO movement_words (word, meaning) VALUES ('EXAMPLE', 'Buy')",
        "INSERT INTO share_reports (id, file_name, state, created_by, created_at, entry_count, price_count, security_count, kept_count) VALUES (gen_random_uuid(), 'invented.xls', 'Discarded', gen_random_uuid(), now(), 0, 0, 0, 0)",
        "INSERT INTO share_report_numbers (share_report_id, number_print, key_id) SELECT id, 'example', 999 FROM share_reports LIMIT 1",
        "INSERT INTO share_report_recognised (id, share_report_id, security_id) SELECT gen_random_uuid(), r.id, s.id FROM share_reports r, securities s LIMIT 1",
        "INSERT INTO bill_reminders (person_id, what, due, telling, notice, over, again, at) SELECT id, gen_random_uuid(), '2027-01-14', 'Early', 'bill:example', false, 0, now() FROM people LIMIT 1",
        "INSERT INTO feed_connections (id, provider, name, added_at, limited_by, can_do_more, is_paused) VALUES (gen_random_uuid(), 'example', 'Example', now(), 'example', false, false)",
        "INSERT INTO feed_banks (id, connection_id, ref_print, ref) SELECT gen_random_uuid(), id, 'example', '\\x01'::bytea FROM feed_connections LIMIT 1",
        "INSERT INTO feed_accounts (id, bank_id, ref_print, ref, is_our_currency, is_there, state, unread_accepted, show_next, off_count, same_count) SELECT gen_random_uuid(), id, 'example', '\\x01'::bytea, true, true, 'New', ARRAY[]::text[], false, 0, 0 FROM feed_banks LIMIT 1",
        "INSERT INTO feed_ids (account_id, feed_id, transaction_id, import_id) SELECT t.account_id, 'example:1', t.id, i.id FROM imports i, transactions t LIMIT 1",
        "INSERT INTO feed_left_out (account_id, feed_id, payment, date, amount_cents, description) SELECT id, 'example:2', gen_random_uuid(), '2026-12-01', -100, 'EXAMPLE' FROM accounts LIMIT 1",
        "INSERT INTO feed_pending (feed_account_id, place, date, amount_cents, description) SELECT id, 0, '2026-12-24', -100, 'EXAMPLE' FROM feed_accounts LIMIT 1",
        "INSERT INTO feed_paces (limited_by, next_call_at) VALUES ('example', now())",
        "INSERT INTO feed_turns (connection_id, due_at, failures) SELECT id, now(), 0 FROM feed_connections LIMIT 1",
        "INSERT INTO calendar_hidden_categories (person_id, category_id) SELECT p.id, c.id FROM people p, categories c LIMIT 1",
        "INSERT INTO recurring_dismissals (account_id, key) SELECT id, 'example' FROM accounts LIMIT 1",
        "INSERT INTO recurring_exceptions (item_id, due, kind) SELECT id, first_due, 'Skipped' FROM recurring_items LIMIT 1",
        "INSERT INTO security_past_codes (security_id, code, until) SELECT id, 'OLD', '2026-01-01' FROM securities LIMIT 1",
        "INSERT INTO week_changes (number, starts, was, changed_by, changed_at) VALUES (1, 0, 1, gen_random_uuid(), now())",
        "INSERT INTO transaction_splits (transaction_id, part, amount_cents, category_id, note) SELECT id, 1, amount_cents, category_id, '' FROM transactions WHERE category_id IS NOT NULL LIMIT 1",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HouseholdMemory MemoryOf(ProsperaFactory host) => host.Services.GetRequiredService<HouseholdMemory>();

    private Task<T> WithAsync<T>(ProsperaFactory host, Func<ProsperaDbContext, Task<T>> work) => fixture.WithDatabaseAsync(work, host);

    private Task<T> AskingAsync<T>(ProsperaFactory host, Func<ProsperaDbContext, Task<T>> work) => fixture.AsARequestAsync(work, host);

    private Task<int> SqlAsync(ProsperaFactory host, string sql) => WithAsync(host, db => db.Database.ExecuteSqlRawAsync(sql, Ct));

    private Task<List<string>> ListAsync(ProsperaFactory host, string sql) => WithAsync(host, db => db.Database.SqlQueryRaw<string>(sql).ToListAsync(Ct));

    private Task<int> WatchAsync(ProsperaFactory host) => WithAsync(host, async db =>
    {
        await HouseholdVersion.WatchEveryTableAsync(db, Ct);
        return 0;
    });

    private async Task<HttpClient> LoadDemoAsync(ProsperaFactory host, string? subject = null)
    {
        var alex = subject ?? ProsperaFixture.NewSubject();
        var api = await fixture.ApiClientAsync(host, ProsperaRoles.Member, alex);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Example" });
        var folder = Directory.CreateTempSubdirectory("prospera-demo-");
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var direct = host.CreateClient();
        var output = new StringWriter();
        var options = Options.Parse(["load", "--as", alex, "--server", "http://localhost", "--authority", fixture.Issuer, "--out", folder.FullName, "--today", "2026-12-26"], TimeProvider.System);
        Assert.True(await DemoProgram.RunAsync(options, provider, direct, output, Ct) == 0, output.ToString());
        folder.Delete(true);
        return api;
    }

    /// <summary>
    /// Goes through every table there is, so one that is added later is checked too. One with nothing in it can't be, and fails.
    /// </summary>
    [Fact]
    public async Task A_write_to_any_table_ends_what_is_remembered()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var api = await LoadDemoAsync(host);
        var memory = MemoryOf(host);
        var scenario = (await api.CallAsync<ListScenariosResponse>(HttpMethod.Get, "/prospera/v1/scenarios")).Scenarios.First(s => s.Changes.Count > 0).Id;
        Func<Task>[] questions =
        [
            () => api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 }),
            () => api.CallAsync<CompareScenariosResponse>(HttpMethod.Post, "/prospera/v1/scenarios:compare", new CompareScenariosRequest { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario } } } }),
            () => api.CallAsync<ListGoalProgressResponse>(HttpMethod.Get, "/prospera/v1/goals:progress"),
        ];
        async Task<int> WorkedOutAsync()
        {
            var before = memory.WorkedOut;
            foreach (var ask in questions) await ask();
            return memory.WorkedOut - before;
        }

        foreach (var row in Rows) Assert.Equal(1, await SqlAsync(host, row));
        await WorkedOutAsync();
        Assert.Equal(0, await WorkedOutAsync());

        var tables = await ListAsync(host, """SELECT relname::text AS "Value" FROM pg_class WHERE relkind = 'r' AND relnamespace = current_schema()::regnamespace ORDER BY 1""");
        tables.RemoveAll(t => t is "household_version" or "__EFMigrationsHistory" || HouseholdVersion.LeftOut.Contains(t));
        Assert.Contains("transactions", tables);
        foreach (var table in tables)
        {
            var column = Assert.Single(await ListAsync(host, $"""SELECT attname::text AS "Value" FROM pg_attribute WHERE attrelid = '{table}'::regclass AND attnum > 0 AND NOT attisdropped AND attgenerated = '' AND attidentity = '' ORDER BY attnum LIMIT 1"""));
            // Straight in the database, past everything that the server does when it writes.
            var written = await SqlAsync(host, $"UPDATE {table} SET {column} = {column} WHERE ctid = (SELECT min(ctid) FROM {table})");
            Assert.True(written == 1, $"Nothing is in {table}, so it can't be checked: add a row to Rows.");
            Assert.True(await WorkedOutAsync() == questions.Length, $"A write to {table} left an old answer showing.");
            Assert.Equal(["household_moved", "household_moved_all"], await ListAsync(host, $"""SELECT tgname::text AS "Value" FROM pg_trigger WHERE tgrelid = '{table}'::regclass AND NOT tgisinternal AND tgenabled = 'O' ORDER BY 1"""));
        }

        Assert.Equal(0, await WorkedOutAsync());
        // Without its trigger a write goes unnoticed, which is what the loop above would find. The next start puts it back.
        await SqlAsync(host, "DROP TRIGGER household_moved ON goals");
        await SqlAsync(host, "UPDATE goals SET name = name");
        Assert.Equal(0, await WorkedOutAsync());
        await WithAsync(host, async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER household_moved_all ON goals", Ct);
            await HouseholdVersion.WatchEveryTableAsync(db, Ct);
            return 0;
        });
        await SqlAsync(host, "UPDATE goals SET name = name");
        Assert.Equal(questions.Length, await WorkedOutAsync());
        // Nothing written: neither a look, nor a write that finds nothing, such as the clean-up of old drafts.
        await SqlAsync(host, "UPDATE imports SET state = state WHERE false");
        await SqlAsync(host, "SELECT 1 FROM accounts FOR UPDATE");
        Assert.Equal(0, await WorkedOutAsync());
    }

    /// <summary>A table may be left out only when nothing remembered reads it, so everything must still be answered without it.</summary>
    [Fact]
    public async Task A_table_that_is_left_out_is_read_by_nothing_remembered()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var api = await LoadDemoAsync(host);
        var scenario = (await api.CallAsync<ListScenariosResponse>(HttpMethod.Get, "/prospera/v1/scenarios")).Scenarios.First(s => s.Changes.Count > 0).Id;
        Assert.Equal(["assistant_calls", "bill_reminders", "feed_paces", "feed_turns", "kept_rows", "kept_tables", "rule_counts", "sent_forms"], HouseholdVersion.LeftOut);
        foreach (var table in HouseholdVersion.LeftOut)
        {
            // It may be one that only a newer version has. It loses a trigger it was given before it was left out.
            await SqlAsync(host, $"CREATE TABLE IF NOT EXISTS {table} (id integer)");
            await SqlAsync(host, $"CREATE TRIGGER household_moved AFTER INSERT ON {table} FOR EACH ROW EXECUTE FUNCTION household_moved()");
            await WatchAsync(host);
            Assert.Empty(await ListAsync(host, $"""SELECT tgname::text AS "Value" FROM pg_trigger WHERE tgrelid = '{table}'::regclass AND NOT tgisinternal"""));
            await SqlAsync(host, $"ALTER TABLE {table} RENAME TO not_there_{table}");
        }

        var memory = MemoryOf(host);
        var before = memory.WorkedOut;
        await api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 1, ByPerson = true });
        await api.CallAsync<CompareScenariosResponse>(HttpMethod.Post, "/prospera/v1/scenarios:compare", new CompareScenariosRequest { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario } } } });
        await api.CallAsync<ListGoalProgressResponse>(HttpMethod.Get, "/prospera/v1/goals:progress");
        Assert.Equal(3, memory.WorkedOut - before);
    }

    /// <summary>All of Foyer shares a few connections. A forecast holds none while it is worked out, so pages that wait for one don't use them up.</summary>
    [Fact]
    public async Task Many_pages_at_once_fit_the_connections_there_are()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var alex = ProsperaFixture.NewSubject();
        using var api = await LoadDemoAsync(host, alex);
        using var page = await ProsperaFixture.PageClientAsync(host, alex);
        var limits = new Npgsql.NpgsqlConnectionStringBuilder(host.Services.GetRequiredService<Npgsql.NpgsqlDataSource>().ConnectionString);
        Assert.Equal((20, 15), (limits.MaxPoolSize, limits.CommandTimeout));

        string[] addresses = ["/prospera/overview", "/prospera/week", "/prospera/forecast", "/prospera/whatif", "/prospera/goals", "/prospera/transactions", "/prospera/accounts", "/prospera/flow"];
        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            using var answer = await page.GetAsync(addresses[i % addresses.Length] + $"?time={i}", Ct);
            return $"{addresses[i % addresses.Length]} {(int)answer.StatusCode}";
        }));

        Assert.All(answers, a => Assert.EndsWith(" 200", a, StringComparison.Ordinal));
    }

    /// <summary>A table that is written whenever a page is opened would leave nothing remembered. Goes through every address there is.</summary>
    [Fact]
    public async Task Looking_moves_nothing_on()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var alex = ProsperaFixture.NewSubject();
        using var api = await LoadDemoAsync(host, alex);
        Task<string> VersionAsync() => WithAsync(host, db => HouseholdVersion.ReadAsync(db, Ct));
        // The first time Foyer knows them, who they are there is written down. That's once: opening anything moves nothing after it, and nor does signing in again.
        using (await ProsperaFixture.PageClientAsync(host, alex)) await api.GetStringAsync("/prospera/v1/me", Ct);
        Assert.Equal(1, await WithAsync(host, db => db.People.CountAsync(p => p.HomePersonId != null, Ct)));
        var before = await VersionAsync();

        using var page = await ProsperaFixture.PageClientAsync(host, alex);
        var addresses = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.Parameters.Count == 0 && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") != false)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/')).Where(a => a.StartsWith("/prospera/", StringComparison.Ordinal)).Distinct().Order().ToList();
        Assert.Contains("/prospera/whatif", addresses);
        Assert.Contains("/prospera/v1/transactions", addresses);
        foreach (var address in addresses)
        {
            using var response = await (address.StartsWith("/prospera/v1/", StringComparison.Ordinal) ? api : page).GetAsync(address, Ct);
            Assert.True(before == await VersionAsync(), $"Opening {address} moved the version on, so nothing would stay remembered.");
        }
    }

    /// <summary>Going back to an older image, and forward again: the triggers are the database's, so they stay whoever writes.</summary>
    [Fact]
    public async Task A_database_that_a_newer_version_has_been_at_still_counts_every_write()
    {
        var connection = fixture.NewDatabase();
        await using (var newer = new ProsperaFactory(connection, fixture.Issuer, Today))
        {
            _ = newer.Server;
            await SqlAsync(newer, """INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('29990101000000_FromANewerVersion', '99.0.0')""");
            await SqlAsync(newer, "CREATE TABLE from_a_newer_version (id integer)");
        }

        await using var older = new ProsperaFactory(connection, fixture.Issuer, Today);
        using var home = await Household.CreateAsync(fixture, older);
        var version = await WithAsync(older, db => HouseholdVersion.ReadAsync(db, Ct));
        foreach (var write in new[] { "INSERT INTO from_a_newer_version VALUES (1)", "UPDATE people SET display_name = display_name" })
        {
            await SqlAsync(older, write);
            var now = await WithAsync(older, db => HouseholdVersion.ReadAsync(db, Ct));
            Assert.NotEqual(version, now);
            version = now;
        }
    }

    [Fact]
    public async Task What_is_shown_is_what_is_recorded_however_it_was_written()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var account = await home.AddAsync(home.NewAccount(AccountKind.Savings, 100_00));
        async Task<long> ShownAsync() => (await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 })).Points[0].NetWorthCents;
        Assert.Equal(100_00, await ShownAsync());

        await SqlAsync(host, "UPDATE accounts SET opening_balance_cents = 20000");
        Assert.Equal(200_00, await ShownAsync());

        await WithAsync(host, db => db.Accounts.ExecuteUpdateAsync(a => a.SetProperty(x => x.OpeningBalanceCents, 300_00), Ct));
        Assert.Equal(300_00, await ShownAsync());

        var spent = await home.SpendAsync(account, Household.Day(2026, 12, 1), -50_00);
        Assert.Equal((250_00, -50_00), (await ShownAsync(), spent.AmountCents));

        // Not there for anyone else until it is committed, and never if it isn't.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await using (var never = await db.Database.BeginTransactionAsync(Ct))
            {
                await db.Transactions.ExecuteDeleteAsync(Ct);
                Assert.Equal(250_00, await ShownAsync());
                await never.RollbackAsync(Ct);
            }

            Assert.Equal(250_00, await ShownAsync());
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            // What a savepoint takes back must not make the next write in the same transaction go unnoticed.
            await transaction.CreateSavepointAsync("before", Ct);
            await db.Transactions.ExecuteDeleteAsync(Ct);
            await transaction.RollbackToSavepointAsync("before", Ct);
            await db.Transactions.ExecuteUpdateAsync(t => t.SetProperty(x => x.AmountCents, -60_00), Ct);
            Assert.Equal(250_00, await ShownAsync());
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(240_00, await ShownAsync());
        await SqlAsync(host, "TRUNCATE transactions CASCADE");
        Assert.Equal(300_00, await ShownAsync());
    }

    [Fact]
    public async Task Two_writes_at_once_dont_wait_for_each_other_and_both_count()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        await using var one = host.Services.CreateAsyncScope();
        await using var two = host.Services.CreateAsyncScope();
        var (first, second) = (one.ServiceProvider.GetRequiredService<ProsperaDbContext>(), two.ServiceProvider.GetRequiredService<ProsperaDbContext>());
        Task<string> VersionAsync() => WithAsync(host, db => HouseholdVersion.ReadAsync(db, Ct));
        var versions = new List<string> { await VersionAsync() };

        await using var begun = await first.Database.BeginTransactionAsync(Ct);
        await using var later = await second.Database.BeginTransactionAsync(Ct);
        await first.People.Where(p => p.Id == Guid.Parse(home.Alex.Id)).ExecuteUpdateAsync(p => p.SetProperty(x => x.DisplayName, "One"), Ct);
        await second.People.Where(p => p.Id == Guid.Parse(home.Sam.Id)).ExecuteUpdateAsync(p => p.SetProperty(x => x.DisplayName, "Two"), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        versions.Add(await VersionAsync());
        await later.CommitAsync(Ct);
        versions.Add(await VersionAsync());
        await begun.CommitAsync(Ct);
        versions.Add(await VersionAsync());

        Assert.Equal(versions[0], versions[1]);
        Assert.Equal(3, versions.Distinct().Count());
    }

    /// <summary>A question whose answer is everyone's name, which can be held up between reading it and giving it.</summary>
    private sealed class Names
    {
        public TaskCompletionSource Read { get; } = new();
        public TaskCompletionSource Give { get; } = new();

        public Task<string> AskAsync(HouseholdMemory memory, ProsperaDbContext db, CancellationToken ct) => memory.AskAsync<string>(db, "names", async (services, stopping) =>
        {
            var names = string.Join(' ', await services.GetRequiredService<ProsperaDbContext>().People.Select(p => p.DisplayName).OrderBy(n => n).ToListAsync(stopping));
            Read.TrySetResult();
            return async () =>
            {
                await Give.Task;
                return names;
            };
        }, _ => 100, ct);
    }

    [Fact]
    public async Task A_write_while_it_is_worked_out_is_never_missed()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var memory = MemoryOf(host);
        await SqlAsync(host, "UPDATE people SET display_name = 'Before'");
        var names = new Names();
        Task<string> AskAsync() => WithAsync(host, db => names.AskAsync(memory, db, Ct));

        var early = AskAsync();
        await names.Read.Task.WaitAsync(Ct);
        await SqlAsync(host, "UPDATE people SET display_name = 'After'");
        var late = AskAsync();
        names.Give.SetResult();

        Assert.Equal("Before Before", await early);
        Assert.Equal("After After", await late);
        Assert.Equal("After After", await AskAsync());
    }

    [Fact]
    public async Task Everyone_who_asks_at_once_gets_one_answer_and_one_who_gives_up_ends_nothing()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var memory = MemoryOf(host);
        var before = memory.WorkedOut;
        var names = new Names();
        using var impatient = new CancellationTokenSource();

        var givesUp = WithAsync(host, db => names.AskAsync(memory, db, impatient.Token));
        await names.Read.Task.WaitAsync(Ct);
        var others = Enumerable.Range(0, 5).Select(_ => WithAsync(host, db => names.AskAsync(memory, db, Ct))).ToList();
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => givesUp);
        names.Give.SetResult();

        Assert.Single((await Task.WhenAll(others)).Distinct());
        Assert.Equal(1, memory.WorkedOut - before);
    }

    [Fact]
    public async Task A_new_day_a_refusal_and_too_much_are_not_remembered()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var time = new SetTime { Now = new(2026, 12, 26, 2, 0, 0, TimeSpan.Zero) };
        var clock = new HouseholdClock(time, host.Services.GetRequiredService<Foyer.IZones>());
        var memory = new HouseholdMemory(host.Services.GetRequiredService<IServiceScopeFactory>(), clock, host.Services.GetRequiredService<IHostApplicationLifetime>(), new HttpContextAccessor(), host.Services.GetRequiredService<HomeChoices>(), new Foyer.HomeMemory(1L << 30), NullLogger<HouseholdMemory>.Instance);
        Task<string> DayAsync(object question, long bytes = 1) => WithAsync(host, db => memory.AskAsync<string>(db, question, (_, _) => Task.FromResult(() => Task.FromResult(clock.Today().ToString("O"))), _ => bytes, Ct));

        Assert.Equal("2026-12-26", await DayAsync("day"));
        time.Now = time.Now.AddDays(1);
        Assert.Equal("2026-12-27", await DayAsync("day"));
        // As it's changed on the Settings page.
        (await home.Client.PutAsJsonAsync("/v1/settings/home.time_zone", new { value = "Pacific/Honolulu" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("2026-12-26", await DayAsync("day"));

        var refusals = 0;
        Task<string> RefuseAsync() => WithAsync(host, db => memory.AskAsync<string>(db, "refused", (_, _) =>
        {
            refusals++;
            throw RpcErrors.Precondition("No.");
        }, _ => 1, Ct));
        await Assert.ThrowsAsync<Grpc.Core.RpcException>(RefuseAsync);
        await Assert.ThrowsAsync<Grpc.Core.RpcException>(RefuseAsync);
        Assert.Equal(2, refusals);

        // By number, then by size, and what was asked longest ago goes first.
        const long MostBytes = 16_000_000;
        for (var i = 0; i < 40 + 10; i++) await DayAsync(i);
        Assert.Equal(40, memory.Kept.Count);
        var worked = memory.WorkedOut;
        await DayAsync(40 + 9);
        Assert.Equal(0, memory.WorkedOut - worked);
        await DayAsync(0);
        Assert.Equal(1, memory.WorkedOut - worked);
        for (var i = 0; i < 4; i++) await DayAsync($"large {i}", MostBytes / 3);
        Assert.InRange(memory.Kept.Bytes, 1, MostBytes);
        await DayAsync("too large", MostBytes + 1);
        Assert.InRange(memory.Kept.Bytes, 1, MostBytes);
    }

    /// <summary>The same question at the same version, in two homes: each has an answer of its own, and its own one is remembered.</summary>
    [Fact]
    public async Task Two_homes_never_get_each_others_answer()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var memory = MemoryOf(host);
        var (a, b) = (Foyer.CurrentHome.Id, Guid.NewGuid());
        async Task<string> InAsync(Guid one)
        {
            using var _ = Foyer.CurrentHome.Be(one);
            return await WithAsync(host, db => memory.AskAsync<string>(db, "whose", (_, _) => Task.FromResult(() => Task.FromResult(Foyer.CurrentHome.Id.ToString())), _ => 1, Ct));
        }

        foreach (var one in new[] { a, b, a, b }) Assert.Equal($"{one}", await InAsync(one));
        // Both are still there.
        var worked = memory.WorkedOut;
        foreach (var one in new[] { a, b }) Assert.Equal($"{one}", await InAsync(one));
        Assert.Equal(worked, memory.WorkedOut);
    }

    /// <summary>What an assistant may be told is less, so the same question has two answers, whoever asks first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_assistant_and_a_person_never_get_each_others_answer(bool assistantFirst)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var http = new HttpContextAccessor();
        var memory = new HouseholdMemory(host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<HouseholdClock>(), host.Services.GetRequiredService<IHostApplicationLifetime>(), http, host.Services.GetRequiredService<HomeChoices>(), new Foyer.HomeMemory(1L << 30), NullLogger<HouseholdMemory>.Instance);

        foreach (var assistant in new[] { assistantFirst, !assistantFirst, assistantFirst })
        {
            http.HttpContext = By(assistant);
            var (whole, part) = await AskingAsync(host, db => memory.AskAsync<Tuple<string, string>>(Seen(db, assistant), "who", async (services, _) =>
            {
                var reading = services.GetRequiredService<HouseholdReading>();
                var shared = await reading.ShareAsync("part", () => Task.FromResult($"{reading.ForAssistant}"), 1);
                return () => Task.FromResult(Tuple.Create($"{reading.ForAssistant}", shared));
            }, _ => 1, Ct));
            Assert.Equal(($"{assistant}", $"{assistant}"), (whole, part));
        }

        Assert.Equal(2, memory.WorkedOut);
    }

    /// <summary>An answer that has someone's records isn't given to whoever may not see them, and an assistant whose request wasn't narrowed gets none.</summary>
    [Fact]
    public async Task Assistants_share_an_answer_only_when_they_see_the_same()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var (http, alex, sam) = (new HttpContextAccessor(), Guid.Parse(home.Alex.Id), Guid.Parse(home.Sam.Id));
        var memory = new HouseholdMemory(host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<HouseholdClock>(), host.Services.GetRequiredService<IHostApplicationLifetime>(), http, host.Services.GetRequiredService<HomeChoices>(), new Foyer.HomeMemory(1L << 30), NullLogger<HouseholdMemory>.Instance);

        http.HttpContext = By(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PeopleAsync(null));
        Assert.Equal(["1", "2", "1", "2"], [await PeopleAsync(new(alex, [])), await PeopleAsync(new(alex, [sam])), await PeopleAsync(new(alex, [])), await PeopleAsync(new(alex, [sam]))]);
        Assert.Equal(2, memory.WorkedOut);
        http.HttpContext = By(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PeopleAsync(new(alex, [])));

        Task<string> PeopleAsync(Sight? sight) => AskingAsync(host, db =>
        {
            if (sight is not null) db.Narrow(sight);
            return memory.AskAsync<string>(db, "how many", async (services, stopping) =>
            {
                var seen = await services.GetRequiredService<ProsperaDbContext>().SeenPeople.CountAsync(stopping);
                return () => Task.FromResult($"{seen}");
            }, _ => 1, Ct);
        });
    }

    [Fact]
    public async Task An_assistants_answers_are_never_queued_and_a_person_waits_for_one_at_most()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var http = new HttpContextAccessor();
        var memory = new HouseholdMemory(host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<HouseholdClock>(), host.Services.GetRequiredService<IHostApplicationLifetime>(), http, host.Services.GetRequiredService<HomeChoices>(), new Foyer.HomeMemory(1L << 30), NullLogger<HouseholdMemory>.Instance);
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var (begun, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        using var impatient = new CancellationTokenSource();

        var first = AskAsync("assistant", true, impatient.Token);
        await await Task.WhenAny(begun.Task, first);
        // Its caller gives up, but it is still being worked out, so no other is taken on: neither again nor behind it.
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        for (var i = 0; i < 5; i++) await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => AskAsync($"another {i}", true, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct));
        // Whoever asks the same is given that answer.
        var same = AskAsync("assistant", true, Ct);
        await Task.Delay(300, Ct);
        var person = AskAsync("person", false, Ct);
        await Task.Delay(300, Ct);
        go.SetResult();
        await Task.WhenAll(same, person);

        Assert.Equal(["assistant", "person"], order);
        Assert.Equal("another", await AskAsync("another", true, Ct));

        Task<string> AskAsync(string name, bool assistant, CancellationToken ct)
        {
            http.HttpContext = By(assistant);
            return AskingAsync(host, db => memory.AskAsync<string>(Seen(db, assistant), name, (_, _) => Task.FromResult<Func<Task<string>>>(async () =>
            {
                order.Enqueue(name);
                begun.TrySetResult();
                await go.Task;
                return name;
            }), _ => 1, ct));
        }
    }

    /// <summary>Asking without waiting is for pages: it lets no assistant begin work and go on, nor says anything of an assistant's answers.</summary>
    [Fact]
    public async Task An_assistant_always_waits_and_a_page_isnt_told_of_its_answer()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await Household.CreateAsync(fixture, host);
        var http = new HttpContextAccessor();
        var memory = new HouseholdMemory(host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<HouseholdClock>(), host.Services.GetRequiredService<IHostApplicationLifetime>(), http, host.Services.GetRequiredService<HomeChoices>(), new Foyer.HomeMemory(1L << 30), NullLogger<HouseholdMemory>.Instance);
        var go = new TaskCompletionSource();

        var assistants = AskAsync("goals", true);
        await Task.Delay(300, Ct);
        Assert.False(assistants.IsCompleted);
        Assert.Equal(Grpc.Core.StatusCode.FailedPrecondition, (await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => AskAsync("other", true))).StatusCode);
        Assert.Equal(1, memory.WorkedOut);
        go.SetResult();
        Assert.Equal("goals for True", await assistants);

        // The assistant's is remembered, but a page's has yet to be worked out.
        Assert.Equal(Grpc.Core.StatusCode.Unavailable, (await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => AskAsync("goals", false))).StatusCode);
        Assert.Equal("goals for False", await AskAsync("goals", false, waits: true));
        Assert.Equal("goals for False", await AskAsync("goals", false));
        Assert.Equal("goals for True", await AskAsync("goals", true));
        Assert.Equal(2, memory.WorkedOut);

        Task<string> AskAsync(string name, bool assistant, bool waits = false)
        {
            http.HttpContext = By(assistant);
            return AskingAsync(host, db => memory.AskAsync<string>(Seen(db, assistant), name, async (_, _) =>
            {
                await Task.Delay(100, Ct);
                return async () =>
                {
                    await go.Task;
                    return $"{name} for {assistant}";
                };
            }, _ => 1, Ct, waits));
        }
    }

    /// <summary>What an assistant's request reads is narrowed when it is let in, before anything is asked.</summary>
    private static ProsperaDbContext Seen(ProsperaDbContext db, bool assistant, params Guid[] agreed)
    {
        if (assistant) db.Narrow(new(Asker, agreed));
        return db;
    }

    private static readonly Guid Asker = Guid.NewGuid();

    private static DefaultHttpContext By(bool assistant) =>
        new() { User = new(new ClaimsIdentity(assistant ? [new(Foyer.Roles.ClaimType, Foyer.Roles.Adult), new(Foyer.Roles.AssistantClaim, "helper")] : [new(Foyer.Roles.ClaimType, Foyer.Roles.Adult)], "test")) };

    private sealed class SetTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
