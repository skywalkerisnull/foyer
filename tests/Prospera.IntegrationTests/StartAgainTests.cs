using Foyer;
using System.Net;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.StartAgain;
using Prospera.Tests.Excel;

namespace Prospera.IntegrationTests;

/// <summary>Clearing all of Prospera and putting it back, each test on a database of its own.</summary>
public sealed class StartAgainTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const string Address = "/prospera/v1/start-again";
    private const string Phrase = "clear everything";

    /// <summary>Each table, and that somebody has thought about what clearing does with it. "gone" is copied and cleared.</summary>
    private static readonly string[] Gone =
    [
        "account_csv_mappings", "account_number_keys", "account_numbers", "account_offsets", "account_rate_steps", "account_shares", "account_terms", "accounts",
        "assistant_agreements", "assistant_calls", "assumptions", "bank_categories", "bill_reminders", "budget_accounts", "budgets", "calendar_hidden_categories", "categories", "category_rules", "changed_fields", "changes",
        "envelope_accounts", "envelope_amounts", "envelope_categories", "envelope_moves", "envelopes", "feed_accounts", "feed_banks", "feed_connections", "feed_ids", "feed_left_out", "feed_paces", "feed_pending", "feed_turns", "goals", "holding_entries", "import_answers", "import_files",
        "import_given_ids", "import_recognised", "imports", "link_lots", "movement_words", "owed_openings", "pay_details", "payment_answers", "people", "person_tax", "reconciliation_ticks", "reconciliations",
        "recorded_values", "recurring_amounts", "recurring_dismissals", "recurring_exceptions", "recurring_items", "rental_details", "rental_flows", "rule_counts",
        "scenario_change_owners", "scenario_changes", "scenarios", "securities", "security_past_codes", "security_prices", "security_splits", "sent_forms", "share_report_numbers", "share_report_recognised", "share_reports",
        "transaction_splits", "transactions",
    ];

    private readonly string alex = ProsperaFixture.NewSubject();
    private readonly SetClock clock = new("2026-12-28T02:00:00Z");
    private string connection = null!;
    private ProsperaFactory host = null!;
    private HttpClient api = null!;
    private NpgsqlDataSource db = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        connection = fixture.NewDatabase();
        host = new ProsperaFactory(connection, fixture.Issuer, now: clock);
        api = await fixture.ApiClientAsync(host, ProsperaRoles.Member, alex);
        db = NpgsqlDataSource.Create(connection);
    }

    public async ValueTask DisposeAsync()
    {
        api.Dispose();
        await db.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task Every_table_is_cleared_or_left_alone_on_purpose() =>
        Assert.Equal(Gone.Concat(KeptCopies.LeftAlone).Order(StringComparer.Ordinal), (await TablesAsync()).Order(StringComparer.Ordinal));

    [Fact]
    public async Task Cleared_it_is_as_a_new_one_and_put_back_it_is_as_it_was()
    {
        await LinkAsync("Alex Example");
        await LoadAsync();
        // What the invented household hasn't got, so that every table has something. Not that it was cleared before, nor another day for weeks to start on, which stays.
        foreach (var row in HouseholdMemoryTests.Rows.Where(r => !r.Contains("start_agains", StringComparison.Ordinal) && !r.Contains("week_changes", StringComparison.Ordinal)))
        {
            Assert.Equal(1, await fixture.WithDatabaseAsync(d => d.Database.ExecuteSqlRawAsync(row, Ct), host));
        }

        // An uploaded file doesn't come back, which has a test of its own, nor what was pending.
        await RunAsync("UPDATE prospera.imports SET state = 'Discarded', content = NULL WHERE state = 'Draft'; DELETE FROM prospera.import_files; DELETE FROM prospera.feed_pending");
        var before = await AnswersAsync();
        var rows = await RowsAsync();
        // Nobody has sent a form, asked as an assistant or been asked about a rule, and the files and what was pending were just taken away.
        Assert.Equal(["assistant_calls", "feed_pending", "import_files", "rule_counts", "sent_forms"], Gone.Where(t => rows[t].Count == 0));
        var version = await VersionAsync();

        var status = await ClearAsync();

        var cleared = Assert.Single(status.Events);
        Assert.Equal((StartAgainKind.Cleared, "Alex Example", true, KeptCopyState.Kept), (cleared.Kind, cleared.ByName, cleared.ByCaller, cleared.Copy));
        Assert.Equal(TimeSpan.FromDays(7), cleared.KeptUntil.ToDateTimeOffset() - cleared.At.ToDateTimeOffset());
        Assert.Equal((rows["accounts"].Count, rows["transactions"].Count), (cleared.Accounts, cleared.Transactions));
        Assert.True(await VersionAsync() > version);
        await AssertAsNewAsync();
        Assert.Null((await GetAsync<GetMeResponse>("/prospera/v1/me")).Person);
        Assert.Empty((await GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true")).Accounts);

        // The invented household goes into a cleared one as into a new one.
        await LinkAsync("Alex Example");
        await LoadAsync();
        await PutBackAsync(cleared.Id);

        var after = await RowsAsync();
        foreach (var table in Gone.Except(["assistant_agreements"])) Assert.Equal(rows[table], after[table]);
        Assert.Equal(before, await AnswersAsync());

        // And it goes on: what counts up doesn't meet what was put back.
        var account = (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts[0];
        var renamed = await api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions",
            new CreateTransactionRequest { AccountId = account.Id, Date = Household.Day(2026, 12, 27), AmountCents = -5_00, Description = "After it came back" });
        Assert.NotEmpty((await GetAsync<ListChangesResponse>($"/prospera/v1/changes?record_id={renamed.Id}")).Changes);
    }

    [Fact]
    public async Task The_day_weeks_start_on_stays_and_what_was_there_comes_back_as_it_was()
    {
        await LinkAsync("Alex");
        await AccountAsync("First");
        async Task<List<Budget>> BudgetsAsync() => [.. (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets];
        var before = Assert.Single(await BudgetsAsync(), b => b.PersonId.Length == 0).StartWeek;
        await api.CallAsync<WeekStart>(HttpMethod.Put, "/prospera/v1/budget-week", new ChangeWeekStartRequest { Starts = Google.Type.DayOfWeek.Sunday });

        var cleared = (await ClearAsync()).LatestId;

        await LinkAsync("Alex again");
        Assert.All(await BudgetsAsync(), b => Assert.Equal((Google.Type.DayOfWeek.Sunday, 1u, DayOfWeek.Sunday),
            (b.WeekStarts, b.WeekNumber, new DateOnly(b.StartWeek.Year, b.StartWeek.Month, b.StartWeek.Day).DayOfWeek)));

        // Its own first day, a Monday's, is no other day for that.
        await PutBackAsync(cleared);
        var after = Assert.Single(await BudgetsAsync(), b => b.PersonId.Length == 0);
        Assert.Equal((before, Google.Type.DayOfWeek.Sunday, 1u), (after.StartWeek, after.WeekStarts, after.WeekNumber));
    }

    /// <summary>Both are read from the change record, which is cleared and put back with the rest.</summary>
    [Fact]
    public async Task Undoing_and_dismissing_a_banks_rates_behave_after_clearing_and_putting_back()
    {
        var me = await LinkAsync("Alex");
        using var home = new Household { Client = api, Alex = me, Sam = me };
        async Task<(Account Used, Account Dismissed)> LoansAsync()
        {
            var from = await AccountAsync("Everyday", 1_000_00);
            var (used, dismissed) = (await NotedTermsTests.AddLoanAsync(home), await NotedTermsTests.AddLoanAsync(home));
            foreach (var loan in new[] { used, dismissed })
            {
                await NotedTermsTests.ImportAsync(home, loan);
                await NotedTermsTests.EnterAsync(home, loan, from, 0, (Household.Day(2026, 10, 15), 510));
            }

            return (used, dismissed);
        }

        Task<NotedTerms> ReadAsync(Account loan) => home.GetAsync<NotedTerms>($"/prospera/v1/accounts/{loan.Id}/notedTerms");
        async Task<NotedTerms> UseAsync(Account loan)
        {
            var seen = await ReadAsync(loan);
            return await home.PostAsync<NotedTerms>($"/prospera/v1/accounts/{loan.Id}/notedTerms:use", new UseNotedTermsRequest { Version = seen.Version, Offer = seen.Offer, Lines = { seen.Rates.Where(r => r.Line > 0).Select(r => r.Line) } });
        }

        var (first, second) = await LoansAsync();
        await UseAsync(first);
        await home.PostAsync<NotedTerms>($"/prospera/v1/accounts/{second.Id}/notedTerms:dismiss", new DismissNotedTermsRequest { Offer = (await ReadAsync(second)).Offer });

        var cleared = (await ClearAsync()).LatestId;

        // Nothing of before counts for the new ones.
        var again = await LinkAsync("Alex again");
        using var anew = new Household { Client = api, Alex = again, Sam = again };
        var fresh = await NotedTermsTests.AddLoanAsync(anew);
        await NotedTermsTests.ImportAsync(anew, fresh);
        Assert.Equal((NotedTermsState.Offered, null), ((await ReadAsync(fresh)).State, (await ReadAsync(fresh)).Undo));

        await PutBackAsync(cleared);

        var used = await ReadAsync(first);
        Assert.Equal((NotedTermsState.Unspecified, 510), (used.State, Assert.Single(used.Undo.Rates).RateBp));
        Assert.Equal(NotedTermsState.Dismissed, (await ReadAsync(second)).State);
        var undone = await home.PostAsync<NotedTerms>($"/prospera/v1/accounts/{first.Id}/notedTerms:undo", new UndoNotedTermsRequest { Version = used.Version });
        Assert.Equal((NotedTermsState.Dismissed, null), (undone.State, undone.Undo));
        // What is recorded now comes after what was put back.
        Assert.Single((await UseAsync(second)).Undo.Rates);
    }

    [Fact]
    public async Task What_was_entered_since_is_kept_in_its_turn()
    {
        await LinkAsync("Alex");
        await AccountAsync("First");
        var first = (await ClearAsync()).LatestId;
        await LinkAsync("Alex again");
        await AccountAsync("Second");

        var swapped = await PutBackAsync(first);

        Assert.Equal(["First"], await NamesAsync());
        Assert.Equal((StartAgainKind.PutBack, "Alex again", KeptCopyState.Kept, 1), (swapped.Events[0].Kind, swapped.Events[0].ByName, swapped.Events[0].Copy, swapped.Events[0].Accounts));
        Assert.Equal(KeptCopyState.PutBack, swapped.Events[1].Copy);

        var again = await PutBackAsync(swapped.LatestId);
        Assert.Equal(["Second"], await NamesAsync());
        Assert.Equal("Alex", again.Events[0].ByName);
        Assert.Equal(1L, await CopiesAsync());
        await SendPutBackAsync(first, again.LatestId).AssertRefusedAsync(StatusCode.NotFound);
    }

    [Fact]
    public async Task It_needs_the_words_a_person_and_the_latest()
    {
        await SendClearAsync("", Phrase).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await LinkAsync("Alex");
        await AccountAsync("Everyday");

        foreach (var typed in new[] { "", "clear", "clear everything now" }) await SendClearAsync("", typed).AssertRefusedAsync(StatusCode.InvalidArgument);
        await SendClearAsync("", Phrase, "not an id").AssertRefusedAsync(StatusCode.InvalidArgument);
        await SendClearAsync(Guid.NewGuid().ToString(), Phrase).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal(["Everyday"], await NamesAsync());
        Assert.Equal(0L, await CopiesAsync());

        // A phone writes a capital by itself.
        (await SendClearAsync("", " Clear everything ")).EnsureSuccessStatusCode();
        Assert.Empty(await NamesAsync());
    }

    [Fact]
    public async Task Neither_a_child_nor_a_stranger_can()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        foreach (var role in (string?[])[ProsperaFixture.Child, ProsperaFixture.NoRole, null])
        {
            using var other = await fixture.ApiClientAsync(host, role, ProsperaFixture.NewSubject());
            foreach (var call in (Func<Task<HttpResponseMessage>>[])[
                () => other.CallRawAsync(HttpMethod.Get, Address),
                () => other.CallRawAsync(HttpMethod.Post, Address, new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), Phrase = Phrase }),
                () => other.CallRawAsync(HttpMethod.Post, $"{Address}/{Guid.NewGuid()}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString() })])
            {
                using var answer = await call();
                // Foyer says to some that there is no such part.
                Assert.True(role is null ? answer.StatusCode == HttpStatusCode.Unauthorized : answer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{role}: {(int)answer.StatusCode}");
            }
        }

        Assert.Equal(["Everyday"], await NamesAsync());
    }

    [Fact]
    public async Task The_same_request_twice_and_two_people_at_once_clear_once()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        var id = Guid.NewGuid().ToString();
        (await SendClearAsync("", Phrase, id)).EnsureSuccessStatusCode();
        await LinkAsync("Alex");
        await AccountAsync("New");
        (await SendClearAsync("", Phrase, id)).EnsureSuccessStatusCode();
        Assert.Equal(["New"], await NamesAsync());
        Assert.Equal(1L, await CopiesAsync());

        var latest = (await StatusAsync()).LatestId;
        var both = await Task.WhenAll(SendClearAsync(latest, Phrase), SendClearAsync(latest, Phrase));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], both.Select(b => b.StatusCode).Order());
        Assert.Equal(2L, await CopiesAsync());
    }

    [Fact]
    public async Task While_someone_is_saving_it_is_refused_and_changes_nothing()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        var rows = await RowsAsync();
        await using (var other = await db.OpenConnectionAsync(Ct))
        await using (var saving = await other.BeginTransactionAsync(Ct))
        {
            await using var hold = new NpgsqlCommand("SELECT 1 FROM prospera.accounts FOR UPDATE", other, saving);
            await hold.ExecuteNonQueryAsync(Ct);
            var refused = await SendClearAsync("", Phrase).AssertRefusedAsync(StatusCode.FailedPrecondition);
            Assert.Contains("busy", refused.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        var after = await RowsAsync();
        foreach (var table in rows.Keys) Assert.Equal(rows[table], after[table]);
        Assert.Equal(0L, await CopiesAsync());
        await ClearAsync();
    }

    /// <summary>A person refers to nothing, so only when it began says which household one that waited was meant for.</summary>
    [Fact]
    public async Task A_save_that_waited_for_it_is_refused_and_lands_in_neither()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        await RunAsync("""
            CREATE FUNCTION public.linger() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN PERFORM pg_sleep(3); RETURN NULL; END';
            CREATE TRIGGER linger AFTER DELETE ON prospera.accounts FOR EACH STATEMENT EXECUTE FUNCTION public.linger();
            """);
        var clearing = ClearAsync();
        for (var i = 0; i < 300 && !Equals(true, await ScalarAsync("SELECT bool_or(wait_event = 'PgSleep') FROM pg_stat_activity WHERE datname = current_database()")); i++) await Task.Delay(10, Ct);

        await api.CallRawAsync(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" }).AssertRefusedAsync(StatusCode.Aborted);

        var cleared = (await clearing).LatestId;
        await RunAsync("DROP TRIGGER linger ON prospera.accounts; DROP FUNCTION public.linger()");
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM prospera.people"));
        // Sent again it is a save like any other.
        await LinkAsync("Alex");
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        await PutBackAsync(cleared);
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM prospera.people"));
    }

    /// <summary>As when the clock was put back, or a backup went to a server whose clock is behind.</summary>
    [Fact]
    public async Task A_clear_from_a_time_still_to_come_refuses_nothing()
    {
        await LinkAsync("Alex");
        await ClearAsync();
        await RunAsync("UPDATE prospera.start_agains SET done_at = now() + interval '1 hour'");

        await LinkAsync("Alex");

        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM prospera.people"));
    }

    [Fact]
    public async Task What_began_before_it_was_put_back_is_refused_too_whoever_writes_it()
    {
        await LinkAsync("Alex");
        var cleared = (await ClearAsync()).LatestId;
        await using var other = await db.OpenConnectionAsync(Ct);
        await using var saving = await other.BeginTransactionAsync(Ct);
        await using (var begin = new NpgsqlCommand("SELECT now()", other, saving)) await begin.ExecuteScalarAsync(Ct);
        await PutBackAsync(cleared);

        await using var write = new NpgsqlCommand("UPDATE prospera.people SET display_name = 'Meant for the other'", other, saving);
        Assert.Equal(HouseholdVersion.AnotherHousehold, (await Assert.ThrowsAsync<PostgresException>(() => write.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    /// <summary>What the version before kept is a schema. It's put back until its days are over, and goes then. The nightly backup holds its tables while it reads them.</summary>
    [Fact]
    public async Task A_copy_of_the_version_before_goes_back_or_goes_and_while_it_is_being_read_it_is_neither_put_back_nor_deleted()
    {
        // Dropping a schema is the owner's to do, and there are no such copies left by the time there are two users.
        api.Dispose();
        await host.DisposeAsync();
        host = new ProsperaFactory(connection, fixture.Issuer, now: clock) { AsOneUser = true };
        api = await fixture.ApiClientAsync(host, ProsperaRoles.Member, alex);
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        var cleared = (await ClearAsync()).LatestId;
        await AsBeforeAsync(cleared);
        await using (var other = await db.OpenConnectionAsync(Ct))
        await using (var reading = await other.BeginTransactionAsync(Ct))
        {
            await using var hold = new NpgsqlCommand($"LOCK TABLE prospera_kept_{Guid.Parse(cleared):N}.accounts IN ACCESS SHARE MODE", other, reading);
            await hold.ExecuteNonQueryAsync(Ct);
            var refused = await SendPutBackAsync(cleared, cleared).AssertRefusedAsync(StatusCode.FailedPrecondition);
            Assert.Contains("busy", refused.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Empty(await NamesAsync());

            await RunAsync("UPDATE prospera.start_agains SET kept_until = now() - interval '1 second'");
            await KeptCopyCleaner.RoundAsync(host.Services, Ct);
            Assert.Equal((1L, 1L), (await CopiesAsync(), await ScalarAsync("SELECT count(*) FROM prospera.start_agains WHERE gone_at IS NULL")));
            await RunAsync("UPDATE prospera.start_agains SET kept_until = now() + interval '1 day'");
        }

        await PutBackAsync(cleared);
        Assert.Equal(["Everyday"], await NamesAsync());

        // What was there is kept as rows by now, and the schema is gone.
        Assert.Equal((1L, 0L), (await CopiesAsync(), await ScalarAsync("SELECT count(*) FROM pg_namespace WHERE nspname LIKE 'prospera_kept_%'")));
        cleared = (await ClearAsync()).LatestId;
        await AsBeforeAsync(cleared);
        await RunAsync("UPDATE prospera.start_agains SET kept_until = now() - interval '1 second'");
        await KeptCopyCleaner.RoundAsync(host.Services, Ct);
        Assert.Equal(0L, await CopiesAsync());
    }

    /// <summary>The version before, gone back to, marks a copy past its days as gone, and knows nothing of its rows.</summary>
    [Fact]
    public async Task Rows_of_a_copy_that_was_marked_gone_go_too()
    {
        await LinkAsync("Alex");
        await ClearAsync();
        await RunAsync("UPDATE prospera.start_agains SET gone_at = now()");
        Assert.Equal(1L, await CopiesAsync());
        await KeptCopyCleaner.RoundAsync(host.Services, Ct);
        Assert.Equal((0L, 0L), (await CopiesAsync(), await ScalarAsync("SELECT count(*) FROM prospera.kept_rows")));
    }

    /// <summary>Somebody else's home in the same tables, from step 14 on: what's theirs stays, they aren't kept waiting, and what they save in the middle of it lands.</summary>
    [Fact]
    public async Task Another_homes_records_stay_as_they_are_and_it_goes_on_writing()
    {
        var theirs = Guid.NewGuid();
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        await RunAsync($"""
            ALTER TABLE prospera.household_version DROP CONSTRAINT household_version_pkey;
            INSERT INTO home.households (id, name, created_at) VALUES ('{theirs}', 'Another', now());
            INSERT INTO prospera.people (household_id, id, display_name, created_at) VALUES ('{theirs}', gen_random_uuid(), 'Robin', now());
            """);
        var (ours, before) = (await VersionAsync(), await TheirsAsync());
        await using var other = await db.OpenConnectionAsync(Ct);
        await using (var saving = await other.BeginTransactionAsync(Ct))
        {
            await using var write = new NpgsqlCommand($"INSERT INTO prospera.people (household_id, id, display_name, created_at) VALUES ('{theirs}', gen_random_uuid(), 'Kim', now())", other, saving);
            await write.ExecuteNonQueryAsync(Ct);
            Assert.Equal(ours, await VersionAsync());

            var cleared = (await ClearAsync()).LatestId;
            Assert.Equal(before, await TheirsAsync());
            await PutBackAsync(cleared);
            await saving.CommitAsync(Ct);
        }

        Assert.Equal(["Everyday"], await NamesAsync());
        Assert.Equal(2L, await ScalarAsync($"SELECT count(*) FROM prospera.people WHERE household_id = '{theirs}'"));
        Assert.Equal((1L, 0L), (await ScalarAsync("SELECT count(DISTINCT household_id) FROM prospera.kept_rows"), await ScalarAsync($"SELECT count(*) FROM prospera.kept_rows WHERE household_id = '{theirs}' OR row::text LIKE '%Robin%'")));

        async Task<object?> TheirsAsync() => await ScalarAsync($"SELECT to_jsonb(p)::text FROM prospera.people p WHERE household_id = '{theirs}' AND display_name = 'Robin'");
    }

    /// <summary>Whom a copy names in Foyer goes along when two there are made one, and is nobody once they've gone.</summary>
    [Fact]
    public async Task Who_someone_is_in_Foyer_comes_back_as_it_is_now()
    {
        await LinkAsync("Alex");
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        foreach (var (id, name) in new[] { (one, "One"), (two, "Two") }) await RunAsync($"INSERT INTO home.people (id, name, name_key, role, colour, never_signs_in, created_at, updated_at) VALUES ('{id}', '{name}', '{name}', 1, 1, false, now(), now())");
        // Whoever asks is known there as well, or they'd be shown the door.
        await RunAsync($"INSERT INTO home.people (id, name, name_key, role, subject, colour, never_signs_in, created_at, updated_at) VALUES (gen_random_uuid(), 'Alex', 'alex', 1, '{alex}', 1, false, now(), now())");
        await RunAsync($"UPDATE prospera.people SET person_id = '{one}'");
        var cleared = (await ClearAsync()).LatestId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var about = scope.ServiceProvider.GetServices<Foyer.IAboutPeople>().Single(a => a.Module == "prospera");
            Assert.Equal((true, false), (await about.HoldsAsync(one, Ct), await about.HoldsAsync(two, Ct)));
            await about.MoveAsync(one, two, Ct);
            Assert.Equal((false, true), (await about.HoldsAsync(one, Ct), await about.HoldsAsync(two, Ct)));
        }

        cleared = (await PutBackAsync(cleared)).LatestId;
        Assert.Equal(two, await ScalarAsync("SELECT person_id FROM prospera.people"));

        cleared = (await ClearAsync()).LatestId;
        await RunAsync($"DELETE FROM home.people WHERE id = '{two}'");
        await PutBackAsync(cleared);
        Assert.Equal((1L, 0L), (await ScalarAsync("SELECT count(*) FROM prospera.people"), await ScalarAsync("SELECT count(person_id) FROM prospera.people")));
    }

    /// <summary>As when the server or the database stops half way.</summary>
    [Fact]
    public async Task Cut_off_half_way_nothing_has_happened_and_it_can_be_done_again()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        await CutOffAsync("DELETE", () => SendClearAsync("", Phrase));
        Assert.Equal(0L, await CopiesAsync());

        var cleared = (await ClearAsync()).LatestId;
        await LinkAsync("Alex");
        await AccountAsync("Since");
        await CutOffAsync("INSERT", () => SendPutBackAsync(cleared, cleared));
        Assert.Equal(1L, await CopiesAsync());

        await PutBackAsync(cleared);
        Assert.Equal(["Everyday"], await NamesAsync());
    }

    /// <summary>Ends the connection while accounts are being written, when the copy is made and other tables are cleared already.</summary>
    private async Task CutOffAsync(string write, Func<Task<HttpResponseMessage>> send)
    {
        var before = await RowsAsync();
        await RunAsync($"""
            CREATE FUNCTION public.linger() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN PERFORM pg_sleep(60); RETURN NULL; END';
            CREATE TRIGGER linger AFTER {write} ON prospera.accounts FOR EACH STATEMENT EXECUTE FUNCTION public.linger();
            """);
        var sent = send();
        for (var i = 0; i < 300 && !Equals(true, await ScalarAsync("SELECT bool_or(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep'")); i++) await Task.Delay(100, Ct);
        using (var answer = await sent) Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
        await RunAsync("DROP TRIGGER linger ON prospera.accounts; DROP FUNCTION public.linger()");
        var after = await RowsAsync();
        foreach (var table in before.Keys) Assert.Equal(before[table], after[table]);
    }

    /// <summary>The migration that made the record says that older copies fit, and the one before it says nothing.</summary>
    [Fact]
    public async Task A_copy_from_before_a_migration_goes_back_only_if_that_said_it_can()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        var cleared = (await ClearAsync()).LatestId;
        const string list = "table_name = '__EFMigrationsHistory'", id = "row->>'MigrationId'";

        await RunAsync($"CREATE TABLE public.whole AS SELECT * FROM prospera.kept_rows WHERE {list}; DELETE FROM prospera.kept_rows WHERE {list} AND {id} LIKE '%_ZoneOfABill'");
        var refused = await SendPutBackAsync(cleared, cleared).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Contains("update", refused.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(KeptCopyState.Kept, (await StatusAsync()).Events[0].Copy);
        Assert.Equal(1L, await CopiesAsync());

        await RunAsync($"DELETE FROM prospera.kept_rows WHERE {list}; INSERT INTO prospera.kept_rows SELECT * FROM public.whole WHERE {id} NOT LIKE '%_StartAgain'");
        await PutBackAsync(cleared);
        Assert.Equal(["Everyday"], await NamesAsync());
    }

    [Fact]
    public async Task Someone_who_is_reading_goes_on_reading_what_was_there()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        await using var other = await db.OpenConnectionAsync(Ct);
        await using var reading = await other.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM prospera.people", other, reading);
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));

        await ClearAsync();

        count.CommandText = "SELECT count(*) FROM prospera.accounts";
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task What_was_open_before_finds_nothing_to_attach_to()
    {
        await LinkAsync("Alex");
        var account = await AccountAsync("Everyday");
        var category = (await GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories[0];
        using var browser = await ProsperaFixture.PageClientAsync(host, alex);
        var form = await browser.ReadPageAsync("/prospera/transactions/add");
        await ClearAsync();

        await api.CallRawAsync(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Household.Day(2026, 12, 27), AmountCents = -1_00, Description = "Late" })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
        (string, string)[] typed = [("account_id", account.Id), ("date", "2026-12-27"), ("amount", "12.34"), ("direction", "out"), ("description", "Late")];
        using (var sent = await browser.SendAsync(Pages.FormRequest(form, "/prospera/transactions/add", typed), Ct))
        {
            Assert.StartsWith("/prospera/choose", sent.Headers.Location!.ToString(), StringComparison.Ordinal);
        }

        var person = await LinkAsync("Alex");
        await api.CallRawAsync(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Household.Day(2026, 12, 27), AmountCents = -1_00, Description = "Late" })
            .AssertRefusedAsync(StatusCode.NotFound);
        using (var sent = await browser.SendAsync(Pages.FormRequest(form, "/prospera/transactions/add", typed), Ct)) Assert.True((int)sent.StatusCode is 409 or 422, $"{(int)sent.StatusCode}");
        var request = new CreateAccountRequest { Name = "Other", Kind = AccountKind.Transaction, OpeningDate = Household.Day(2026, 1, 1), Owners = { new AccountOwner { PersonId = person.Id, BasisPoints = 10000 } } };
        var other = await api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", request);
        using var lost = await api.CallRawAsync(HttpMethod.Post, "/prospera/v1/transactions",
            new CreateTransactionRequest { AccountId = other.Id, Date = Household.Day(2026, 12, 27), AmountCents = -1_00, Description = "Late", CategoryId = category.Id });
        Assert.False(lost.IsSuccessStatusCode);
        Assert.Empty((await RowsAsync())["transactions"]);
    }

    [Fact]
    public async Task Nothing_remembered_survives()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday", 1234_00);
        using var browser = await ProsperaFixture.PageClientAsync(host, alex);
        var worth = await GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth");
        var forecast = await ForecastAsync();
        Assert.Contains("1,234", await browser.ReadPageAsync("/prospera/overview"), StringComparison.Ordinal);

        var cleared = await ClearAsync();
        await LinkAsync("Alex");
        Assert.NotEqual(worth, await GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth"));
        Assert.NotEqual(WithoutVersions(forecast), WithoutVersions(await ForecastAsync()));
        Assert.DoesNotContain("1,234", await browser.ReadPageAsync("/prospera/overview"), StringComparison.Ordinal);

        await PutBackAsync(cleared.LatestId);
        Assert.Equal(worth, await GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth"));
        Assert.Equal(WithoutVersions(forecast), WithoutVersions(await ForecastAsync()));
        Assert.Contains("1,234", await browser.ReadPageAsync("/prospera/overview"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_fits_after_an_update_or_is_refused_whole()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        var cleared = (await ClearAsync()).LatestId;
        await LinkAsync("Alex");
        await AccountAsync("Since");
        var since = await RowsAsync();

        foreach (var (update, undo) in new[]
        {
            ("ALTER TABLE prospera.accounts ADD COLUMN must int; UPDATE prospera.accounts SET must = 1; ALTER TABLE prospera.accounts ALTER COLUMN must SET NOT NULL", "ALTER TABLE prospera.accounts DROP COLUMN must"),
            ("ALTER TABLE prospera.accounts RENAME COLUMN institution TO bank", "ALTER TABLE prospera.accounts RENAME COLUMN bank TO institution"),
            ("ALTER TABLE prospera.goals RENAME TO aims", "ALTER TABLE prospera.aims RENAME TO goals"),
            ("ALTER TABLE prospera.accounts ADD CONSTRAINT not_before CHECK (name <> 'Everyday')", "ALTER TABLE prospera.accounts DROP CONSTRAINT not_before"),
        })
        {
            await RunAsync(update);
            var refused = await SendPutBackAsync(cleared, cleared).AssertRefusedAsync(StatusCode.FailedPrecondition);
            Assert.Contains("update", refused.GetProperty("message").GetString(), StringComparison.Ordinal);
            await RunAsync(undo);
            var after = await RowsAsync();
            foreach (var table in Gone) Assert.Equal(since[table], after[table]);
        }

        await RunAsync("ALTER TABLE prospera.accounts ADD COLUMN extra int NOT NULL DEFAULT 7; CREATE TABLE prospera.added (id int PRIMARY KEY, household_id uuid NOT NULL); INSERT INTO prospera.added SELECT 1, id FROM home.households; " + $"GRANT ALL ON prospera.added TO {Foyer.Tests.TheApp.Name}");
        await PutBackAsync(cleared);
        Assert.Equal(["Everyday"], await NamesAsync());
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM prospera.accounts WHERE extra = 7"));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM prospera.added"));
    }

    /// <summary>Every part shares the database and its login. Were a connection on another's tables, or tied to them, nothing of anybody's would go.</summary>
    [Fact]
    public async Task Another_parts_tables_are_never_touched()
    {
        await LinkAsync("Alex");
        await AccountAsync("Everyday");
        var cleared = Guid.Parse((await ClearAsync()).LatestId);
        await LinkAsync("Alex");
        await AccountAsync("Since");
        await RunAsync($"CREATE SCHEMA other; CREATE TABLE other.precious (id int PRIMARY KEY); INSERT INTO other.precious VALUES (1); GRANT USAGE ON SCHEMA other TO {Foyer.Tests.TheApp.Name}; GRANT ALL ON other.precious TO {Foyer.Tests.TheApp.Name}");
        var before = await RowsAsync();

        foreach (var path in new[] { "other", "other, prospera", "nowhere" })
        {
            foreach (var act in new Func<KeptCopies, Task>[] { c => c.ClearAsync(Guid.NewGuid(), Ct), c => c.PutBackAsync(cleared, Guid.NewGuid(), Ct) })
            {
                await using var scope = host.Services.CreateAsyncScope();
                // Where it looks is said with every question, so this can only be a context that was made wrongly.
                var wrong = new ServiceCollection().AddSingleton(scope.ServiceProvider.GetRequiredService<Npgsql.NpgsqlDataSource>()).AddModuleDatabaseFactoryOfItsOwn<ProsperaDbContext>("prospera", path);
                await using var made = wrong.BuildServiceProvider();
                await using var data = await made.GetRequiredService<IDbContextFactory<ProsperaDbContext>>().CreateDbContextAsync(Ct);
                await using var transaction = await data.Database.BeginTransactionAsync(Ct);
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => act(ActivatorUtilities.CreateInstance<KeptCopies>(scope.ServiceProvider, data)));
                Assert.Contains("on Prospera's own tables", refused.Message, StringComparison.Ordinal);
                await transaction.CommitAsync(Ct); // whatever it had done by then would stay
            }
        }

        await SameAsync();

        // Deleting the account would take this row too.
        await RunAsync("CREATE TABLE other.points (account uuid REFERENCES prospera.accounts ON DELETE CASCADE); INSERT INTO other.points SELECT id FROM prospera.accounts");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await using var transaction = await data.Database.BeginTransactionAsync(Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<KeptCopies>().ClearAsync(Guid.NewGuid(), Ct));
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM other.points"));
        await SameAsync();

        async Task SameAsync()
        {
            var after = await RowsAsync();
            foreach (var table in Gone) Assert.Equal(before[table], after[table]);
            Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM other.precious"));
            Assert.Equal(1L, await CopiesAsync());
        }
    }

    [Fact]
    public async Task A_copy_goes_after_its_7_days_and_three_are_kept_at_most()
    {
        await LinkAsync("Alex");
        for (var i = 0; i < 3; i++)
        {
            await ClearAsync();
            await LinkAsync("Alex");
            await RunAsync("UPDATE prospera.start_agains SET kept_until = kept_until - interval '1 day'");
        }

        var status = await StatusAsync();
        await SendClearAsync(status.LatestId, Phrase).AssertRefusedAsync(StatusCode.FailedPrecondition);
        // At the limit it still swaps.
        var oldest = status.Events[^1].Id;
        status = await PutBackAsync(status.Events[0].Id);
        Assert.Equal(3L, await CopiesAsync());

        await RunAsync("UPDATE prospera.start_agains SET kept_until = kept_until - interval '4 days 1 second'");
        await SendPutBackAsync(oldest, status.LatestId).AssertRefusedAsync(StatusCode.NotFound);
        await KeptCopyCleaner.RoundAsync(host.Services, Ct);

        Assert.Equal(2L, await CopiesAsync());
        status = await StatusAsync();
        Assert.Equal(KeptCopyState.Deleted, status.Events[^1].Copy);
        await ClearAsync();
    }

    [Fact]
    public async Task An_uploaded_file_and_an_agreement_are_not_brought_back()
    {
        await LinkAsync("Alex");
        await RunAsync("""
            INSERT INTO prospera.assistant_agreements (person_id, agreed_at, ends_at) SELECT id, now(), now() + interval '90 days' FROM prospera.people;
            """);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<Server.Data.ProsperaDbContext>();
            data.Imports.Add(new() { Id = Guid.NewGuid(), FileName = "invented.csv", Format = Server.Imports.ImportFormat.Csv, State = ImportState.Draft, CreatedBy = await PersonAsync(), CreatedAt = clock.Now, Content = [1, 2, 3] });
            data.ShareReports.Add(new() { Id = Guid.NewGuid(), FileName = "invented.xls", State = ImportState.Draft, CreatedBy = await PersonAsync(), CreatedAt = clock.Now, Content = [1, 2, 3] });
            await data.SaveChangesAsync(Ct);
        }

        var cleared = await ClearAsync();
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM prospera.kept_rows WHERE table_name = 'imports' AND row->>'content' IS NOT NULL"));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM prospera.kept_rows WHERE table_name = 'share_reports' AND row->>'content' IS NOT NULL"));
        await PutBackAsync(cleared.LatestId);
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM prospera.imports WHERE state = 'Discarded' AND content IS NULL"));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM prospera.assistant_agreements"));

        async Task<Guid> PersonAsync() => (Guid)(await ScalarAsync("SELECT id FROM prospera.people"))!;
    }

    [Fact]
    public async Task The_page_clears_and_puts_back_and_everyone_is_told()
    {
        var sam = ProsperaFixture.NewSubject("sam");
        const string page = "/prospera/profile/start-again";
        await LinkAsync("Alex Invented");
        await AccountAsync("Very private name", 98765_43);
        using var browser = await ProsperaFixture.PageClientAsync(host, alex);
        Assert.Contains($"href=\"{page}\"", await browser.ReadPageAsync("/prospera/profile"), StringComparison.Ordinal);
        Assert.DoesNotContain(page, await browser.ReadPageAsync("/prospera/overview"), StringComparison.Ordinal);
        var html = await browser.ReadPageAsync(page);
        Assert.Contains("/prospera/export/everything", html, StringComparison.Ordinal);

        using (var wrong = await browser.SendAsync(Pages.FormRequest(html, page + "/clear", ("phrase", "yes")), Ct)) Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Equal(["Very private name"], await NamesAsync());
        var form = Pages.FormRequest(html, page + "/clear", ("phrase", Phrase));
        var body = await form.Content!.ReadAsStringAsync(Ct);
        using (var sent = await browser.SendAsync(form, Ct)) Assert.Equal((HttpStatusCode.Redirect, page), (sent.StatusCode, sent.Headers.Location!.ToString()));
        Assert.Empty(await NamesAsync());

        // Sent again, as by a second press: done once.
        using (var twice = await browser.PostAsync(page + "/clear", new StringContent(body, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded"), Ct)) Assert.Equal(HttpStatusCode.Redirect, twice.StatusCode);
        Assert.Single((await StatusAsync()).Events);

        // Nobody is anybody yet. Both can find it.
        using var other = await ProsperaFixture.PageClientAsync(host, sam);
        foreach (var each in new[] { browser, other })
        {
            var choose = await each.ReadPageAsync("/prospera/choose");
            Assert.Contains($"href=\"{page}\"", choose, StringComparison.Ordinal);
            Assert.Contains("Alex Invented", choose, StringComparison.Ordinal);
            Assert.Contains("put-back", await each.ReadPageAsync(page), StringComparison.Ordinal);
        }

        using var samApi = await fixture.ApiClientAsync(host, ProsperaRoles.Member, sam);
        await samApi.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Sam" });
        await LinkAsync("Alex Invented");
        const string said = "Alex Invented cleared everything in Prospera";
        Assert.Contains(said, await other.ReadPageAsync("/prospera/attention"), StringComparison.Ordinal);
        Assert.DoesNotContain(said, await browser.ReadPageAsync("/prospera/attention"), StringComparison.Ordinal);

        html = await other.ReadPageAsync(page);
        using (var back = await other.SendAsync(Pages.FormRequest(html, $"{page}/{(await StatusAsync()).LatestId}/put-back"), Ct)) Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal(["Very private name"], await NamesAsync());
        Assert.Contains("Sam put back", Pages.Words(await browser.ReadPageAsync("/prospera/attention")), StringComparison.Ordinal);

        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains("Very private name", StringComparison.Ordinal) || l.Contains("Alex Invented", StringComparison.Ordinal) || l.Contains("98765", StringComparison.Ordinal));
    }

    /// <summary>The invented household.</summary>
    private async Task LoadAsync()
    {
        var folder = Directory.CreateTempSubdirectory("prospera-demo-");
        try
        {
            using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var direct = host.CreateClient();
            using var output = new StringWriter();
            var options = Options.Parse(["load", "--as", alex, "--server", "http://localhost", "--authority", fixture.Issuer, "--out", folder.FullName, "--today", "2026-12-28"], TimeProvider.System);
            Assert.True(await DemoProgram.RunAsync(options, provider, direct, output, Ct) == 0, output.ToString());
        }
        finally
        {
            folder.Delete(true);
        }
    }

    /// <summary>Everything the full export says, a forecast, net worth and what is owed: with the ids, without the versions.</summary>
    private async Task<string> AnswersAsync()
    {
        using var browser = await ProsperaFixture.PageClientAsync(host, alex);
        var file = new ExcelFile(await browser.GetByteArrayAsync("/prospera/export/everything", Ct));
        var said = new System.Text.StringBuilder();
        foreach (var name in file.Names.Where(n => n != "About")) said.Append(name).Append(file[name].Xml).Append('\n');
        foreach (var address in new[] { "/prospera/v1/net-worth", "/prospera/v1/goals", "/prospera/v1/accounts?include_closed=true" })
        {
            said.Append(await api.GetStringAsync(address, Ct)).Append('\n');
        }

        said.Append(await ForecastAsync());
        return WithoutVersions(said.ToString());
    }

    private async Task AssertAsNewAsync()
    {
        var other = fixture.NewDatabase();
        await using var fresh = new ProsperaFactory(other, fixture.Issuer, now: clock);
        using var client = fresh.CreateClient();
        await using var source = NpgsqlDataSource.Create(other);
        var (expected, got) = (await RowsAsync(source, made: true), await RowsAsync(made: true));
        Assert.Equal(expected.Keys.Order(), got.Keys.Order());
        foreach (var table in Gone) Assert.True(expected[table].SequenceEqual(got[table]), $"{table} isn't as in a new one.");
        Assert.NotEmpty(got["categories"]);
        Assert.NotEmpty(got["budgets"]);
    }

    private Task<Dictionary<string, List<string>>> RowsAsync(bool made = false) => RowsAsync(db, made);

    /// <param name="source">Which database.</param>
    /// <param name="made">Without the ids, which are made up each time.</param>
    private static async Task<Dictionary<string, List<string>>> RowsAsync(NpgsqlDataSource source, bool made)
    {
        var rows = new Dictionary<string, List<string>>();
        foreach (var table in await TablesAsync(source))
        {
            await using var read = source.CreateCommand($"SELECT (to_jsonb(t){(made ? " - 'id' - 'household_id'" : "")})::text FROM prospera.\"{table}\" t ORDER BY 1");
            await using var each = await read.ExecuteReaderAsync(Ct);
            var found = rows[table] = [];
            while (await each.ReadAsync(Ct)) found.Add(each.GetString(0));
        }

        return rows;
    }

    private Task<List<string>> TablesAsync() => TablesAsync(db);

    private static async Task<List<string>> TablesAsync(NpgsqlDataSource source)
    {
        await using var read = source.CreateCommand("SELECT relname::text FROM pg_class WHERE relkind IN ('r', 'p') AND relnamespace = 'prospera'::regnamespace");
        await using var each = await read.ExecuteReaderAsync(Ct);
        var found = new List<string>();
        while (await each.ReadAsync(Ct)) found.Add(each.GetString(0));
        return found;
    }

    // A record that was put back has a new version, so that a form from before isn't taken for today's.
    private static string WithoutVersions(string json) => System.Text.RegularExpressions.Regex.Replace(json, "\"version\": *[0-9]+", "");

    private async Task<string> ForecastAsync() =>
        (await api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 10 })).ToString();

    private async Task<long> VersionAsync() => (long)(await ScalarAsync("SELECT sum(moves)::bigint FROM prospera.household_version"))!;

    /// <summary>Of both kinds: rows, and the schemas of the version before.</summary>
    private async Task<long> CopiesAsync() => (long)(await ScalarAsync("SELECT (SELECT count(DISTINCT copy_id) FROM prospera.kept_tables) + (SELECT count(*) FROM pg_namespace WHERE nspname LIKE 'prospera_kept_%')"))!;

    /// <summary>Makes of a copy what the version before would have: a schema, with a table for each.</summary>
    private async Task AsBeforeAsync(string id)
    {
        var (copy, schema) = (Guid.Parse(id), $"prospera_kept_{Guid.Parse(id):N}");
        var tables = (string)(await ScalarAsync($"SELECT string_agg(name, ' ') FROM prospera.kept_tables WHERE copy_id = '{copy}'"))!;
        await RunAsync($"CREATE SCHEMA {schema}; " + string.Concat(tables.Split(' ').Select(t => $"""
            CREATE TABLE {schema}."{t}" AS SELECT r.* FROM prospera.kept_rows k CROSS JOIN LATERAL jsonb_populate_record(NULL::prospera."{t}", k.row) r WHERE k.copy_id = '{copy}' AND k.table_name = '{t}';
            ALTER TABLE {schema}."{t}" DROP COLUMN IF EXISTS household_id;
            """)) + $" ALTER TABLE {schema}.people DROP COLUMN person_id; DELETE FROM {schema}.\"__EFMigrationsHistory\" WHERE \"MigrationId\" >= '20270102055601'; DELETE FROM prospera.kept_rows WHERE copy_id = '{copy}'; DELETE FROM prospera.kept_tables WHERE copy_id = '{copy}'");
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var command = db.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }

    private async Task RunAsync(string sql)
    {
        await using var command = db.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private Task<T> GetAsync<T>(string url) where T : Google.Protobuf.IMessage, new() => api.CallAsync<T>(HttpMethod.Get, url);

    private Task<Person> LinkAsync(string name) => api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = name });

    private async Task<Account> AccountAsync(string name, long opening = 0) => await api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
    {
        Name = name, Kind = AccountKind.Transaction, OpeningDate = Household.Day(2026, 1, 1), OpeningBalanceCents = opening,
        Owners = { new AccountOwner { PersonId = (await GetAsync<GetMeResponse>("/prospera/v1/me")).Person.Id, BasisPoints = 10000 } },
    });

    private async Task<List<string>> NamesAsync() => [.. (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts.Select(a => a.Name)];

    private Task<StartAgainStatus> StatusAsync() => GetAsync<StartAgainStatus>(Address);

    private async Task<StartAgainStatus> ClearAsync() =>
        await api.CallAsync<StartAgainStatus>(HttpMethod.Post, Address, new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), LatestId = (await StatusAsync()).LatestId, Phrase = Phrase });

    private async Task<StartAgainStatus> PutBackAsync(string id) =>
        await api.CallAsync<StartAgainStatus>(HttpMethod.Post, $"{Address}/{id}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString(), LatestId = (await StatusAsync()).LatestId });

    private Task<HttpResponseMessage> SendClearAsync(string latest, string phrase, string? id = null) =>
        api.CallRawAsync(HttpMethod.Post, Address, new StartAgainRequest { RequestId = id ?? Guid.NewGuid().ToString(), LatestId = latest, Phrase = phrase });

    private Task<HttpResponseMessage> SendPutBackAsync(string id, string latest) =>
        api.CallRawAsync(HttpMethod.Post, $"{Address}/{id}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString(), LatestId = latest });
}
