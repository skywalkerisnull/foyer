using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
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
    public async Task Page_by_page()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").WithUsername("owner").WithCommand("-c", "max_connections=300", "-c", "fsync=off", "-c", "shared_preload_libraries=pg_stat_statements,auto_explain", "-c", "pg_stat_statements.track_planning=on", "-c", "pg_stat_statements.max=10000", "-c", "track_activity_query_size=65536").OnTestNetwork().Build();
        await using var oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0").WithPortBinding(8080, true).WithResourceMapping(await File.ReadAllBytesAsync(Path.Combine(Found.Root, "deploy/try/sign-in.json"), Ct), FilePath.Of("/config/sign-in.json"))
            .WithEnvironment("JSON_CONFIG_PATH", "/config/sign-in.json").WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080))).OnTestNetwork().Build();
        await Task.WhenAll(postgres.StartAsync(Ct), oidc.StartAsync(Ct));
        var authority = $"http://localhost:{oidc.GetMappedPublicPort(8080)}/foyer";
        var database = postgres.GetConnectionString();
        string[] settings = ["--Auth:Authority=" + authority, "--Home:FirstIn=Alex", "--Foyer:RunBy=Alex"];
        await using var data = new NpgsqlDataSourceBuilder(database) { ConnectionStringBuilder = { CommandTimeout = 900, ApplicationName = "measure", Options = "-c jit=off" } }.Build();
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
            while (await r.ReadAsync(Ct)) rows.Add([.. Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)!)]);
            return rows;
        }

        await DoAsync($"CREATE EXTENSION pg_stat_statements; CREATE ROLE {TheApp.Name} LOGIN PASSWORD 'made-up'");
        // As it runs today: one user, whom no policy holds.
        await using var one = await Arrangement.StartOnAsync(database, services, false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds, [.. settings, .. Arrangement.AsOneUser(database)]);
        var household = new Foyer.MadeUp.Household(one.Address, new(authority));
        await household.CheckAsync();
        await Foyer.MadeUp.MadeUpProgram.FillAsync(household, new Foyer.MadeUp.When(TimeProvider.System), TextWriter.Null);
        // And as a user they hold.
        await using var two = await Arrangement.StartOnAsync(database, services, false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds, settings);
        var home = one.Home;
        var columns = (await AskAsync($"SELECT n.nspname || '.' || c.relname, a.attname, format_type(a.atttypid, NULL), a.attgenerated <> '' FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname IN {Found.Schemas} AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped")).Where(c => c[3] == "False").ToLookup(c => c[0]);
        string Copy(string table, string whose, string salt, string also = "") =>
            $"INSERT INTO {Q(table)} ({string.Join(", ", columns[table].Select(c => Q(c[1])))}) OVERRIDING SYSTEM VALUE SELECT {string.Join(", ", columns[table].Select(c => c[1] == "household_id" ? whose : c[2] == "uuid" ? $"md5({Q(c[1])}::text || {salt})::uuid" : c[2] == "uuid[]" ? $"ARRAY(SELECT md5(u::text || {salt})::uuid FROM unnest({Q(c[1])}) u)" : Q(c[1])))} FROM {Q(table)}{also}";
        foreach (var schema in columns.Select(c => c.Key.Split('.')[0]).Distinct())
        {
            var m = new MigrationBuilder("x");
            m.DropOldKeys(schema, [.. columns.Where(c => c.Key.StartsWith(schema + ".", StringComparison.Ordinal) && c.Any(x => x[1] == "household_id")).Select(c => c.Key.Split('.')[1])]);
            foreach (var sql in m.Operations.Cast<SqlOperation>()) await DoAsync(sql.Sql);
        }

        var tables = (await Rows.OfAsync(data)).Tables;
        var payments = Copy("prospera.transactions", $"'{home}'::uuid", "'x'||g.n::text", ", generate_series(1, 19) AS g(n) ON CONFLICT DO NOTHING");
        foreach (var keep in (string[])["account_id", "category_id", "payee_id", "import_id", "created_by", "updated_by"]) payments = payments.Replace($"md5(\"{keep}\"::text || 'x'||g.n::text)::uuid", $"\"{keep}\"", StringComparison.Ordinal);
        var at = payments.IndexOf(" SELECT ", StringComparison.Ordinal);
        payments = payments[..at] + payments[at..].Replace("\"date\"", "\"date\" - g.n * 97", StringComparison.Ordinal);
        await DoAsync("SET session_replication_role = replica; " + payments);
        output.WriteLine("The home's own payments: " + (await AskAsync("SELECT count(*) FROM prospera.transactions"))[0][0]);
        var browsers = new[] { await BrowserAsync(one), await BrowserAsync(two) };
        var (pages, seen, left) = (new List<string>(), new HashSet<string> { "/" }, new Queue<string>(["/"]));
        while (left.Count > 0 && pages.Count < 300)
        {
            var page = left.Dequeue();
            using var answer = await browsers[0].GetAsync(page, Ct);
            if (answer.StatusCode != HttpStatusCode.OK || answer.Content.Headers.ContentType?.MediaType != "text/html") continue;
            pages.Add(page);
            foreach (var to in Links().Matches(await answer.Content.ReadAsStringAsync(Ct)).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)))
            {
                if (to.Contains("sign", StringComparison.Ordinal) || !seen.Add(to)) continue;
                if (seen.Count(s => Numbers().Replace(s, "#") == Numbers().Replace(to, "#")) <= 2) left.Enqueue(to);
            }
        }

        output.WriteLine($"{pages.Count} pages");
        var took = new Dictionary<(string Way, string Page), List<double>>();
        // What's remembered is forgotten before each page, as Prospera remembers by this number.
        async Task OpenAsync(string way, HttpClient browser, string page, bool keep)
        {
            await DoAsync("UPDATE prospera.household_version SET moves = moves + 1");
            var clock = Stopwatch.GetTimestamp();
            using var answer = await browser.GetAsync(page, Ct);
            await answer.Content.ReadAsByteArrayAsync(Ct);
            var ms = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
            if (answer.StatusCode != HttpStatusCode.OK) output.WriteLine($"{way} {page}: {(int)answer.StatusCode}");
            if (!keep) return;
            if (!took.TryGetValue((way, page), out var all)) took[(way, page)] = all = [];
            all.Add(ms);
        }

        async Task RoundsAsync(string stage, int rounds)
        {
            await DoAsync("VACUUM ANALYZE");
            for (var round = 0; round <= rounds; round++)
                foreach (var page in pages)
                    foreach (var who in round % 2 == 0 ? (int[])[0, 1] : [1, 0]) await OpenAsync(stage + (who == 0 ? ", no policies" : ", policies"), browsers[who], page, round > 0);
        }

        await RoundsAsync("one home", 7);
        output.WriteLine($"one home: all pages {pages.Sum(p => took[("one home, no policies", p)].Order().ElementAt(3)):0} ms without policies, {pages.Sum(p => took[("one home, policies", p)].Order().ElementAt(3)):0} with");
        foreach (var c in await AskAsync($"SELECT conrelid::regclass::text, quote_ident(conname) FROM pg_constraint WHERE contype = 'c' AND conrelid <> 0 AND connamespace::regnamespace::text IN {Found.Schemas}")) await DoAsync($"ALTER TABLE {c[0]} DROP CONSTRAINT {c[1]}");
        var made = 0;
        foreach (var table in tables)
        {
            try
            {
                await DoAsync($"SET session_replication_role = replica; {Copy(table, "md5('home' || g.n::text)::uuid", "'h'||g.n::text", $", generate_series(1, 30) AS g(n) WHERE household_id = '{home}'{(table == "prospera.transactions" ? " AND date > current_date - 400" : "")} ON CONFLICT DO NOTHING")}".Replace(table == "prospera.account_offsets" ? " ON CONFLICT DO NOTHING" : "\u0001", "", StringComparison.Ordinal));
                made++;
            }
            catch (PostgresException e)
            {
                output.WriteLine($"{table}: {e.MessageText}");
            }
        }

        await DoAsync("INSERT INTO home.households SELECT (jsonb_populate_record(h, jsonb_build_object('id', md5('home' || g::text)::uuid))).* FROM home.households h, generate_series(1, 30) g ON CONFLICT DO NOTHING");
        output.WriteLine($"{made} of {tables.Count} tables copied; " + string.Join("; ", (await AskAsync("SELECT schemaname || '.' || relname, n_live_tup FROM pg_stat_user_tables ORDER BY n_live_tup DESC LIMIT 5")).Select(r => string.Join(' ', r))));
        await RoundsAsync("31 homes", 9);

        string[] ways = ["one home, no policies", "one home, policies", "31 homes, no policies", "31 homes, policies"];
        double Mid(string way, string page) => took[(way, page)].Order().ElementAt(took[(way, page)].Count / 2);
        double Low(string way, string page) => took[(way, page)].Min();
        foreach (var way in ways) output.WriteLine($"{way}: all pages {pages.Sum(p => Mid(way, p)):0} ms; middle {pages.Select(p => Mid(way, p)).Order().ElementAt(pages.Count / 2):0.0} ms; slowest {pages.Max(p => Mid(way, p)):0} ms");
        foreach (var (was, now) in new[] { (ways[2], ways[3]), (ways[0], ways[3]), (ways[0], ways[1]) })
        {
            // Slower than it was by more than a fifth or 50 ms, whichever is more, as the plan has it.
            var slower = pages.Where(p => Mid(now, p) > Mid(was, p) + Math.Max(50, Mid(was, p) / 5)).ToList();
            var either = pages.Where(p => Mid(now, p) > Mid(was, p) * 1.2 || Mid(now, p) > Mid(was, p) + 50).ToList();
            output.WriteLine($"{was} -> {now}: {slower.Count} pages slower by a fifth and 50 ms, {either.Count} by either; of those by either, the lowest times differ so for {either.Count(p => Low(now, p) > Low(was, p) * 1.2 || Low(now, p) > Low(was, p) + 50)}");
            foreach (var p in pages.OrderByDescending(p => Mid(now, p) - Mid(was, p)).Take(25)) output.WriteLine($"  {Mid(was, p):0.0} -> {Mid(now, p):0.0} ms (lowest {Low(was, p):0.0} -> {Low(now, p):0.0}): {p}");
        }

        foreach (var p in pages) output.WriteLine($"PAGE {string.Join(' ', ways.Select(w => Mid(w, p).ToString("0.0", CultureInfo.InvariantCulture)))} {p}");
        // Which questions, for those that are slower.
        foreach (var way in (int[])[0, 1])
        {
            await DoAsync("SELECT pg_stat_statements_reset()");
            foreach (var page in pages) await OpenAsync(ways[2 + way], browsers[way], page, false);
            var rows = await AskAsync("SELECT round((total_exec_time + total_plan_time)::numeric / calls, 2), calls, query FROM pg_stat_statements WHERE query !~ 'pg_stat|household_version SET' ORDER BY total_exec_time + total_plan_time DESC LIMIT 25");
            output.WriteLine($"{ways[2 + way]}, the heaviest questions:");
            foreach (var r in rows) output.WriteLine($"  {r[0]} ms, {r[1]} times: {Short(r[2])}");
        }

        // How PostgreSQL goes about it, for the page that's the most slower.
        var worst = pages.OrderByDescending(p => (Mid(ways[3], p) - Mid(ways[2], p)) / Mid(ways[2], p)).First();
        output.WriteLine($"the worst: {worst}");
        await DoAsync($"ALTER ROLE {TheApp.Name} SET auto_explain.log_min_duration = 20; ALTER ROLE {TheApp.Name} SET auto_explain.log_analyze = on; ALTER ROLE {TheApp.Name} SET auto_explain.log_buffers = on");
        await using var three = await Arrangement.StartOnAsync(database, services, false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds, settings);
        var again = await BrowserAsync(three);
        await OpenAsync(ways[3], again, worst, false);
        var from = DateTime.UtcNow;
        await OpenAsync(ways[3], again, worst, false);
        await Task.Delay(2000, Ct);
        var (_, log) = await postgres.GetLogsAsync(from, default, false, Ct);
        output.WriteLine(log[..Math.Min(log.Length, 60000)]);

        Assert.Fail("Measured; see the output.");
    }

    private static string Short(string sql)
    {
        var q = Spaces().Replace(sql, " ");
        var from = Math.Max(0, q.IndexOf("SELECT", StringComparison.Ordinal));
        return q[from..Math.Min(from + 220, q.Length)];
    }

    private static string Q(string name) => string.Join('.', name.Split('.').Select(p => $"\"{p}\""));

    private static async Task<HttpClient> BrowserAsync(Arrangement foyer)
    {
        var browser = await foyer.SignInAsync("Alex");
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        return browser;
    }

    [GeneratedRegex("href=\"(/[^\"#]*)")]
    private static partial Regex Links();

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f-]{27}|[0-9]+")]
    private static partial Regex Numbers();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
