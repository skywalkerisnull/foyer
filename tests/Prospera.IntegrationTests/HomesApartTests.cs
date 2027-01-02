using System.Diagnostics;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;
using Prospera.Server.Data;

namespace Prospera.IntegrationTests;

/// <summary>Prospera's share of keeping homes apart (docs/design/homes-apart.md, step 6): what the migrations do with what's there, and what two homes see of each other.</summary>
public sealed class HomesApartTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Before = "20270101083847_CalendarCategories";

    /// <summary>What's true of a version before's rows and is no home's.</summary>
    private static readonly string[] New = ["__EFMigrationsHistory", "kept_rows", "kept_tables"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_row_there_was_is_the_one_homes_and_otherwise_as_it_was()
    {
        var connection = fixture.NewDatabase();
        await using var host = new ProsperaFactory(connection, fixture.Issuer, today: new DateOnly(2026, 12, 26));
        await LoadAsync(host);
        foreach (var row in HouseholdMemoryTests.Rows) Assert.Equal(1, await fixture.WithDatabaseAsync(d => d.Database.ExecuteSqlRawAsync(row, Ct), host));
        await using var source = NpgsqlDataSource.Create(connection);
        await using var db = await ProsperaFixture.TablesAsync(connection);
        var migrator = db.GetService<IMigrator>();

        // Back to the version before, which is a migration's way back tried as well, and then on again.
        await migrator.MigrateAsync(Before, Ct);
        Assert.Equal(0L, await ScalarAsync(source, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'prospera' AND column_name = 'household_id'"));
        var (before, shape) = (await RowsAsync(source), await ShapeAsync(source));
        Assert.Equal(["assistant_calls", "rule_counts", "sent_forms"], before.Where(t => t.Value.Count == 0).Select(t => t.Key).Order(StringComparer.Ordinal));

        // While somebody goes on saving.
        using var done = new CancellationTokenSource();
        var (saved, longest) = (0, TimeSpan.Zero);
        var saving = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                var began = Stopwatch.GetTimestamp();
                await ScalarAsync(source, "UPDATE prospera.accounts SET name = name WHERE id = (SELECT min(id::text)::uuid FROM prospera.accounts) RETURNING 1");
                (saved, longest) = (saved + 1, TimeSpan.FromTicks(Math.Max(longest.Ticks, Stopwatch.GetElapsedTime(began).Ticks)));
            }
        }, Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);
        await done.CancelAsync();
        await saving;
        TestContext.Current.SendDiagnosticMessage($"{saved} saves meanwhile, and the longest took {longest.TotalMilliseconds:0} ms.");
        Assert.True(saved > 0);

        var after = await RowsAsync(source);
        foreach (var table in before.Keys.Where(t => t != "household_version")) Assert.Equal(before[table], after[table]);
        Assert.Equal(before["household_version"].Count, after["household_version"].Count);
        var home = (Guid)(await ScalarAsync(source, "SELECT id FROM home.households"))!;
        foreach (var table in before.Keys) Assert.Equal(0L, await ScalarAsync(source, $"SELECT count(*) FROM prospera.\"{table}\" WHERE household_id IS DISTINCT FROM '{home}'"));
        // PostgreSQL knows from the start that they're all one home's, or it would look for this one's as if it had few.
        Assert.Equal("", await ScalarAsync(source, $"SELECT coalesce(string_agg(t, ','), '') FROM unnest('{{{string.Join(',', before.Keys.Where(t => after[t].Count > 0))}}}'::text[]) t WHERE NOT EXISTS (SELECT 1 FROM pg_stats WHERE schemaname = 'prospera' AND tablename = t AND attname = 'household_id')"));

        // The version before reads and writes as it did: each row it adds is the home's without its saying so.
        Assert.Equal(home, await ScalarAsync(source, "INSERT INTO prospera.movement_words (word, meaning) VALUES ('BEFORE', 'Buy') RETURNING household_id"));

        await migrator.MigrateAsync(Before, Ct);
        Assert.Equal(shape, await ShapeAsync(source));
        await migrator.MigrateAsync(cancellationToken: Ct);
    }

    /// <summary>From step 14 on, when there can be a second: its rows are in the same tables, with the same fixed ids, and change nothing here.</summary>
    [Fact]
    public async Task Another_homes_rows_are_in_none_of_this_ones_answers_and_its_writes_end_nothing_remembered_here()
    {
        var connection = fixture.NewDatabase();
        await using var host = new ProsperaFactory(connection, fixture.Issuer, today: new DateOnly(2026, 12, 26));
        using var api = await LoadAsync(host);
        await using var source = NpgsqlDataSource.Create(connection);
        await using (var db = await ProsperaFixture.TablesAsync(connection))
        {
            var step = new MigrationBuilder(db.Database.ProviderName);
            step.DropOldKeys("prospera", [.. (await TablesAsync(source)).Except(New)]);
            foreach (var sql in step.Operations.Cast<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>()) await db.Database.ExecuteSqlRawAsync(sql.Sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), Ct);
        }

        var (home, another) = ((Guid)(await ScalarAsync(source, "SELECT id FROM home.households"))!, Guid.NewGuid());
        var (answers, version) = (await AnswersAsync(api), await VersionAsync(home));
        await ScalarAsync(source, $"INSERT INTO home.households (id, name, created_at) VALUES ('{another}', 'Another', now())");
        // All there is once more, in the other. Ids that are made up are others, those written out in the program are the same.
        await CopyAsync(source, home, another);

        Assert.Equal(version, await VersionAsync(home));
        Assert.Equal(answers, await AnswersAsync(api));
        Assert.Equal(2L, await ScalarAsync(source, "SELECT count(*) FROM prospera.assumptions"));
        Assert.Equal(2L, await ScalarAsync(source, $"SELECT count(*) FROM prospera.budgets WHERE id = '{BudgetEntity.JointId}'"));
        Assert.NotEqual(version, await VersionAsync(another));

        async Task<string> VersionAsync(Guid of)
        {
            await using var scope = host.Services.CreateAsyncScope();
            using var _ = CurrentHome.Be(of);
            return await HouseholdVersion.ReadAsync(scope.ServiceProvider.GetRequiredService<ProsperaDbContext>(), Ct);
        }
    }

    private static async Task CopyAsync(NpgsqlDataSource source, Guid home, Guid another)
    {
        await using var connection = await source.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = connection.CreateCommand();
        // Every uuid but the fixed ones, turned into another by the home it's for. Foreign keys meet again, as the same id becomes the same.
        command.CommandText = $$"""
            CREATE FUNCTION pg_temp.theirs(was jsonb) RETURNS jsonb LANGUAGE sql AS $f$
                SELECT coalesce(jsonb_object_agg(key, CASE WHEN value #>> '{}' ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' AND value #>> '{}' NOT IN ('{{BudgetEntity.JointId}}', '{{AssumptionsEntity.OnlyId}}')
                    THEN to_jsonb(md5((value #>> '{}') || '{{another}}')::uuid) ELSE value END), '{}') FROM jsonb_each(was) $f$;
            SET LOCAL session_replication_role = replica;
            DO $d$
            DECLARE t record;
            BEGIN
                FOR t IN SELECT c.oid::regclass AS name, c.relname, (SELECT string_agg(quote_ident(attname), ', ') FROM pg_attribute a WHERE a.attrelid = c.oid AND attnum > 0 AND NOT attisdropped AND attgenerated = '' AND attname <> 'household_id' AND attidentity = '') AS columns
                    FROM pg_class c WHERE c.relkind = 'r' AND c.relnamespace = 'prospera'::regnamespace AND c.relname NOT IN ('__EFMigrationsHistory', 'kept_rows', 'kept_tables', 'household_version', 'changed_fields')
                LOOP
                    EXECUTE format('INSERT INTO %s (household_id, %s) SELECT %L, %s FROM %s w CROSS JOIN LATERAL jsonb_populate_record(NULL::%s, pg_temp.theirs(to_jsonb(w))) r WHERE w.household_id = %L',
                        t.name, t.columns, '{{another}}', (SELECT string_agg('r.' || trim(x), ', ') FROM unnest(string_to_array(t.columns, ',')) x), t.name, t.name, '{{home}}');
                END LOOP;
            END $d$;
            SET LOCAL session_replication_role = origin;
            UPDATE prospera.people SET person_id = NULL WHERE household_id = '{{another}}';
            """;
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private async Task<HttpClient> LoadAsync(ProsperaFactory host)
    {
        var alex = ProsperaFixture.NewSubject();
        var api = await fixture.ApiClientAsync(host, ProsperaRoles.Member, alex);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Example" });
        var folder = Directory.CreateTempSubdirectory("prospera-demo-");
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var direct = host.CreateClient();
        using var output = new StringWriter();
        var options = Options.Parse(["load", "--as", alex, "--server", "http://localhost", "--authority", fixture.Issuer, "--out", folder.FullName, "--today", "2026-12-26"], TimeProvider.System);
        Assert.True(await DemoProgram.RunAsync(options, provider, direct, output, Ct) == 0, output.ToString());
        folder.Delete(true);
        return api;
    }

    private static async Task<List<string>> AnswersAsync(HttpClient api)
    {
        List<string> said = [(await api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 10, ByPerson = true })).ToString()];
        foreach (var address in new[]
        {
            "net-worth", "net-worth/history", "goals", "goals:progress", "accounts?include_closed=true", "budgets", "budgets/accounts:shortfalls", "budgets/accounts:suggest", "budget-week",
            "calendar-categories", "cardPayments", "categories", "changes?page_size=100", "flow", "forecast/assumptions", "forecast/events", "holdings", "holdings/entries", "holdings/history",
            "imports", "money-in-out", "notedTerms", "paidRates", "pending-payments", "people", "reconciliations", "recurring", "recurring/occurrences", "recurring/suggestions", "rules", "scenarios",
            "securities", "share-reports", "sharing", "sharing/joinedPayments", "transactions?page_size=200", "transfers", "transfers:learnt", "transfers:lots", "transfers:missing",
            "transfers:straightThrough", "transfers:suggest", "transfers:unlinked",
            $"budgets/{BudgetEntity.JointId}/envelopes", $"budgets/{BudgetEntity.JointId}/period?view=BUDGET_VIEW_MONTH&date.year=2026&date.month=12&date.day=15",
        })
        {
            using var answer = await api.GetAsync("/prospera/v1/" + address, Ct);
            said.Add($"{address} {(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync(Ct)}");
        }

        return said;
    }

    private static async Task<List<string>> TablesAsync(NpgsqlDataSource source) =>
        await ListAsync(source, "SELECT relname::text FROM pg_class WHERE relkind = 'r' AND relnamespace = 'prospera'::regnamespace ORDER BY 1");

    /// <summary>Each row as text, without what's new.</summary>
    private static async Task<Dictionary<string, List<string>>> RowsAsync(NpgsqlDataSource source)
    {
        var rows = new Dictionary<string, List<string>>();
        foreach (var table in (await TablesAsync(source)).Except(New)) rows[table] = await ListAsync(source, $"SELECT (to_jsonb(t) - 'household_id' - 'person_id' || CASE '{table}' WHEN 'people' THEN '{{}}' ELSE to_jsonb(t) - 'household_id' END)::text FROM prospera.\"{table}\" t ORDER BY 1");
        return rows;
    }

    /// <summary>Every column, key and index, in PostgreSQL's own words.</summary>
    private static Task<List<string>> ShapeAsync(NpgsqlDataSource source) => ListAsync(source, """
        SELECT x FROM (
            SELECT format('%s.%s %s %s %s', a.attrelid::regclass, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, pg_get_expr(d.adbin, d.adrelid)) x FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid LEFT JOIN pg_attrdef d ON (d.adrelid, d.adnum) = (a.attrelid, a.attnum)
                WHERE c.relnamespace = 'prospera'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
            UNION ALL SELECT format('%s %s %s', conrelid::regclass, conname, pg_get_constraintdef(oid)) FROM pg_constraint WHERE connamespace = 'prospera'::regnamespace
            UNION ALL SELECT indexdef FROM pg_indexes WHERE schemaname = 'prospera'
            UNION ALL SELECT prosrc FROM pg_proc WHERE pronamespace = 'prospera'::regnamespace) e ORDER BY x
        """);

    private static async Task<List<string>> ListAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var found = new List<string>();
        while (await reader.ReadAsync(Ct)) found.Add(reader.GetString(0));
        return found;
    }

    private static async Task<object?> ScalarAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return await command.ExecuteScalarAsync(CancellationToken.None);
    }
}
