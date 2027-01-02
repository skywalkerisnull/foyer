using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: CaptureConsole]
[assembly: AssemblyFixture(typeof(Services))]

namespace Foyer.IntegrationTests.HomesApart;

public sealed partial class MeasureTests(Services services, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_filter_beside_the_policies()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").WithUsername("owner").WithCommand("-c", "max_connections=300", "-c", "fsync=off", "-c", "shared_preload_libraries=pg_stat_statements,auto_explain", "-c", "auto_explain.log_min_duration=1000", "-c", "auto_explain.log_analyze=on", "-c", "auto_explain.log_buffers=on", "-c", "pg_stat_statements.track_planning=on", "-c", "pg_stat_statements.max=10000", "-c", "track_activity_query_size=65536").OnTestNetwork().Build();
        var signIn = Path.Combine(Found.Root, "deploy/try/sign-in.json");
        await using var oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0").WithPortBinding(8080, true).WithResourceMapping(await File.ReadAllBytesAsync(signIn, Ct), FilePath.Of("/config/sign-in.json"))
            .WithEnvironment("JSON_CONFIG_PATH", "/config/sign-in.json").WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080))).OnTestNetwork().Build();
        await Task.WhenAll(postgres.StartAsync(Ct), oidc.StartAsync(Ct));
        var authority = $"http://localhost:{oidc.GetMappedPublicPort(8080)}/foyer";
        var database = postgres.GetConnectionString();
        string[] parts = ["mise", "prospera", "potager", "tablinum", "feeding"];
        await using var foyer = await Arrangement.StartOnAsync(database, services, false, parts, () => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null,
            "--Auth:Authority=" + authority, "--Home:FirstIn=Alex", "--Foyer:RunBy=Alex");
        // Each home's questions in a minute are limited.
        var household = new Foyer.MadeUp.Household(foyer.Address, new(authority));
        await household.CheckAsync();
        await Foyer.MadeUp.MadeUpProgram.FillAsync(household, new Foyer.MadeUp.When(TimeProvider.System), new Lines(output));

        await using var data = new NpgsqlDataSourceBuilder(database) { ConnectionStringBuilder = { CommandTimeout = 600, ApplicationName = "measure", Options = "-c jit=off" } }.Build();
        async Task DoAsync(string sql)
        {
            await using var c = data.CreateCommand(sql);
            await c.ExecuteNonQueryAsync(Ct);
        }

        async Task<List<string[]>> AskAsync(string sql)
        {
            await using var c = data.CreateCommand(sql);
            await using var r = await c.ExecuteReaderAsync(Ct);
            var rows = new List<string[]>();
            while (await r.ReadAsync(Ct)) rows.Add([.. Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)!)]);
            return rows;
        }

        await DoAsync("CREATE EXTENSION pg_stat_statements");
        // Step 6 and step 14 in one go, with the one home's id for what's written next, as the filter is off at first.
        foreach (var work in (Action<MigrationBuilder, string, string[]>[])[(m, s, t) => m.AddTheHome(s, t), (m, s, t) => m.CheckTheHome(s, t), (m, s, t) => m.IndexTheHome(s, t), (m, s, t) => m.DropOldKeys(s, t)])
        {
            foreach (var schema in (string[])["home", "mise", "prospera", "potager", "tablinum", "feeding"])
            {
                var m = new MigrationBuilder("x");
                work(m, schema, Whose.NotYet[schema]);
                foreach (var sql in m.Operations.Cast<SqlOperation>()) await DoAsync(sql.Sql);
            }
        }

        var home = foyer.Home;
        global::Foyer.HomesApart.Those = [.. Whose.NotYetTables];
        var columns = (await AskAsync($"SELECT n.nspname || '.' || c.relname, a.attname, format_type(a.atttypid, NULL), a.attgenerated <> '' FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname IN {Found.Schemas} AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped")).Where(c => c[3] == "False").ToLookup(c => c[0]);
        string Copy(string table, string whose, string salt, string also = "") =>
            $"INSERT INTO {Q(table)} ({string.Join(", ", columns[table].Select(c => Q(c[1])))}) OVERRIDING SYSTEM VALUE SELECT {string.Join(", ", columns[table].Select(c => c[1] == "household_id" ? whose : c[2] == "uuid" ? $"md5({Q(c[1])}::text || {salt})::uuid" : c[2] == "uuid[]" ? $"ARRAY(SELECT md5(u::text || {salt})::uuid FROM unnest({Q(c[1])}) u)" : Q(c[1])))} FROM {Q(table)}{also}";
        // Ids that a check writes out couldn't be made into others.
        foreach (var c in await AskAsync($"SELECT conrelid::regclass::text, quote_ident(conname) FROM pg_constraint WHERE contype = 'c' AND conrelid <> 0 AND connamespace::regnamespace::text IN {Found.Schemas}")) await DoAsync($"ALTER TABLE {c[0]} DROP CONSTRAINT {c[1]}");
        // One home with twenty times the payments, and thirty more, each like the first.
        var payments = Copy("prospera.transactions", $"'{home}'::uuid", "'x'||g.n::text", ", generate_series(1, 19) AS g(n) ON CONFLICT DO NOTHING");
        foreach (var keep in (string[])["account_id", "category_id", "payee_id", "import_id", "created_by", "updated_by"]) payments = payments.Replace($"md5(\"{keep}\"::text || 'x'||g.n::text)::uuid", $"\"{keep}\"", StringComparison.Ordinal);
        var at = payments.IndexOf(" SELECT ", StringComparison.Ordinal);
        payments = payments[..at] + payments[at..].Replace("\"date\"", "\"date\" - g.n * 97", StringComparison.Ordinal);
        await DoAsync("SET session_replication_role = replica; " + payments);
        output.WriteLine("The home's own payments: " + (await AskAsync("SELECT count(*) FROM prospera.transactions"))[0][0]);
        using var browser = await SignInAsync(foyer, authority);
        // Every page the others lead to.
        var (pages, seen, left) = (new List<string>(), new HashSet<string> { "/" }, new Queue<string>(["/"]));
        while (left.Count > 0 && seen.Count < 1500 && pages.Count < 400)
        {
            var page = left.Dequeue();
            using var answer = await browser.GetAsync(page, Ct);
            if (answer.StatusCode != HttpStatusCode.OK || answer.Content.Headers.ContentType?.MediaType != "text/html") continue;
            pages.Add(page);
            foreach (var to in Links().Matches(await answer.Content.ReadAsStringAsync(Ct)).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)))
            {
                if (to.Contains("sign", StringComparison.Ordinal) || !seen.Add(to)) continue;
                // No more than a few of each kind.
                if (seen.Count(s => Numbers().Replace(s, "#") == Numbers().Replace(to, "#")) <= 3) left.Enqueue(to);
            }
        }

        output.WriteLine($"{pages.Count} pages");
        async Task<(string Title, List<string[]> Rows)> OnceAsync(string title, int rounds)
        {
            for (var round = 0; round < rounds; round++)
            {
                if (round == 1) await DoAsync("SET role = 'none'; SELECT pg_stat_statements_reset()");
                foreach (var page in pages) (await browser.GetAsync(page, Ct)).Dispose();
            }

            var rows = await AskAsync("SET role = 'none'; SELECT query, total_exec_time, total_plan_time, calls FROM pg_stat_statements WHERE query ~* '^(--.*\\n|SET [^;]*;|\\s)*(SELECT|WITH)' AND query NOT LIKE '%pg_stat_statements%'");
            output.WriteLine($"{title}: running {rows.Sum(r => double.Parse(r[1], System.Globalization.CultureInfo.InvariantCulture)) / (rounds - 1):0} ms a round");
            foreach (var r in rows.OrderByDescending(r => double.Parse(r[1], System.Globalization.CultureInfo.InvariantCulture) / double.Parse(r[3], System.Globalization.CultureInfo.InvariantCulture)).Take(12))
                output.WriteLine($"  {double.Parse(r[1], System.Globalization.CultureInfo.InvariantCulture) / double.Parse(r[3], System.Globalization.CultureInfo.InvariantCulture):0.00} ms, {r[3]} times: {Short(r[0])}");
            return (title, rows);
        }

        await DoAsync("VACUUM ANALYZE");
        await OnceAsync("one home, larger, no policy", 4);
        var made = 0;
        foreach (var table in Whose.NotYetTables)
        {
            try
            {
                await DoAsync($"SET session_replication_role = replica; {Copy(table, "md5('home' || g.n::text)::uuid", "'h'||g.n::text", $", generate_series(1, 30) AS g(n) WHERE household_id = '{home}'{(table == "prospera.transactions" ? " AND date > current_date - 400" : "")}{(table == "prospera.account_offsets" ? "" : " ON CONFLICT DO NOTHING")}")}");
                made++;
            }
            catch (PostgresException e)
            {
                output.WriteLine($"{table}: {e.MessageText}");
            }
        }

        await DoAsync("INSERT INTO home.households SELECT (jsonb_populate_record(h, jsonb_build_object('id', md5('home' || g::text)::uuid))).* FROM home.households h, generate_series(1, 30) g ON CONFLICT DO NOTHING");
        await DoAsync("CREATE ROLE foyer_app; GRANT pg_read_all_data, pg_write_all_data TO foyer_app");
        foreach (var schema in (string[])["home", "mise", "prospera", "potager", "tablinum", "feeding"]) await DoAsync($"GRANT USAGE ON ALL SEQUENCES IN SCHEMA {schema} TO foyer_app; GRANT USAGE, CREATE ON SCHEMA {schema} TO foyer_app");
        foreach (var table in Whose.NotYetTables) await DoAsync($"ALTER TABLE {Q(table)} ENABLE ROW LEVEL SECURITY; CREATE POLICY home ON {Q(table)} USING (household_id = (SELECT nullif(current_setting('foyer.household', true), '')::uuid)) WITH CHECK (household_id = (SELECT nullif(current_setting('foyer.household', true), '')::uuid))");
        await DoAsync("VACUUM ANALYZE");
        // What the pages ask from here on is asked as a user the policies hold for.
        await DoAsync("ALTER ROLE owner SET role = 'foyer_app'");
        await DoAsync("SET role = 'none'; SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND application_name <> 'measure' AND pid <> pg_backend_pid()");
        output.WriteLine($"{made} tables; " + string.Join("; ", (await AskAsync("SET role = 'none'; SELECT relnamespace::regnamespace || '.' || relname, reltuples::bigint FROM pg_class WHERE relkind = 'r' ORDER BY reltuples DESC LIMIT 6")).Select(r => string.Join(" ", r))));

        await OnceAsync("31 homes, with policies", 4);
        var totals = new Dictionary<bool, List<(double Exec, double Plan, double Calls, double Pages)>> { [false] = [], [true] = [] };
        var each = new Dictionary<bool, Dictionary<string, (double Ms, double Calls)>> { [false] = [], [true] = [] };
        var bad = new Dictionary<bool, int> { [false] = 0, [true] = 0 };
        for (var round = 0; round < 5; round++)
        {
            foreach (var on in round % 2 == 0 ? (bool[])[false, true] : [true, false])
            {
                global::Foyer.HomesApart.On = on;
                await Task.Delay(500, Ct);
                await DoAsync("SET role = 'none'; SELECT pg_stat_statements_reset()");
                var clock = Stopwatch.StartNew();
                foreach (var page in pages)
                {
                    using var answer = await browser.GetAsync(page, Ct);
                    if (answer.StatusCode != HttpStatusCode.OK && bad[on]++ < 5) output.WriteLine($"{on} {page}: {answer.StatusCode}");
                }

                var took = clock.Elapsed.TotalMilliseconds;
                // The first round of each warms up.
                if (round == 0) continue;
                var rows = await AskAsync("SET role = 'none'; SELECT query, total_exec_time, total_plan_time, calls FROM pg_stat_statements WHERE query ~* '^(--.*\\n|SET [^;]*;|\\s)*(SELECT|WITH)' AND query NOT LIKE '%pg_stat_statements%'");
                double N(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
                totals[on].Add((rows.Sum(r => N(r[1])), rows.Sum(r => N(r[2])), rows.Sum(r => N(r[3])), took));
                foreach (var r in rows)
                {
                    var key = Params().Replace(Spaces().Replace(Homes().Replace(r[0], ""), " "), "$");
                    var was = each[on].GetValueOrDefault(key);
                    each[on][key] = (was.Ms + N(r[1]) + N(r[2]), was.Calls + N(r[3]));
                }
            }
        }

        foreach (var on in (bool[])[false, true])
        {
            double Mid(Func<(double Exec, double Plan, double Calls, double Pages), double> of) => totals[on].Select(of).Order().ElementAt(totals[on].Count / 2);
            output.WriteLine($"{(on ? "both" : "policies alone")}: running {Mid(t => t.Exec):0} ms, planning {Mid(t => t.Plan):0} ms, {Mid(t => t.Calls):0} questions, pages {Mid(t => t.Pages):0} ms; refused {bad[on]}; running each round {string.Join(' ', totals[on].Select(t => $"{t.Exec:0}"))}");
        }

        var both = each[false].Where(q => each[true].ContainsKey(q.Key)).Select(q => (q.Key, Was: q.Value.Ms / q.Value.Calls, Now: each[true][q.Key].Ms / each[true][q.Key].Calls, q.Value.Calls)).ToList();
        output.WriteLine($"{both.Count} questions found in both, {each[false].Count} and {each[true].Count} in all");
        foreach (var q in both.OrderByDescending(q => Math.Abs(q.Now - q.Was) * q.Calls).Take(15)) output.WriteLine($"  {q.Was:0.00} -> {q.Now:0.00} ms, {q.Calls:0} times: {q.Key[..Math.Min(140, q.Key.Length)]}");
        output.WriteLine("the heaviest:");
        foreach (var q in both.OrderByDescending(q => q.Was).Take(12)) output.WriteLine($"  {q.Was:0.00} -> {q.Now:0.00} ms: {q.Key[..Math.Min(140, q.Key.Length)]}");
        var (log, log2) = await postgres.GetLogsAsync(ct: Ct);
        var plans = (log2 + log).Split("duration: ").Where(p => p.Contains("Query Text", StringComparison.Ordinal)).ToList();
        output.WriteLine($"{plans.Count} took over a second");
        foreach (var p in plans.GroupBy(p => Regex.Match(p, "FROM [\\s\\S]{80}").Value).SelectMany(g => new[] { g.First(), g.Last() }).Distinct().Take(6)) output.WriteLine("PLAN " + p[..Math.Min(7000, p.Length)]);
        // So that the output is kept whatever the logger does with one that passed.
        Assert.Fail("Measured; see the output.");
    }

    private static string Short(string sql)
    {
        var q = Spaces().Replace(sql, " ");
        var from = Math.Max(0, q.IndexOf("SELECT", StringComparison.Ordinal));
        return q[from..Math.Min(from + 140, q.Length)];
    }

    private static string Q(string name) => string.Join('.', name.Split('.').Select(p => $"\"{p}\""));

    private static async Task<HttpClient> SignInAsync(Arrangement foyer, string authority)
    {
        _ = authority;
        var browser = await foyer.SignInAsync("Alex");
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        return browser;
    }

    private sealed class Lines(ITestOutputHelper output) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override void WriteLine(string? value) => output.WriteLine(value ?? "");
    }

    [GeneratedRegex("href=\"(/[^\"#]*)")]
    private static partial Regex Links();

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f-]{27}|[0-9]+")]
    private static partial Regex Numbers();

    [GeneratedRegex(@"( AND )?\w+\.household_id = \$\d+( AND )?|WHERE \w+\.household_id = \$\d+")]
    private static partial Regex Homes();

    [GeneratedRegex(@"[\s()]+|\bWHERE\b|\bAND\b")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\$\d+")]
    private static partial Regex Params();
}
