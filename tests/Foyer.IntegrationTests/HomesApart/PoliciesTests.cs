using System.Diagnostics;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>A home with something in every table of it, and the real parts. The tests change nothing there that they don't put back.</summary>
public sealed class APolicedHome(Services services) : IAsyncLifetime
{
    public Arrangement Foyer { get; private set; } = null!;
    public Rows Rows { get; private set; } = null!;
    public NpgsqlDataSource Owner { get; private set; } = null!;
    public NpgsqlDataSource App { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var (database, settings) = await MadeUpHome.CopyAsync(services);
        Foyer = await Arrangement.StartOnAsync(database, services, split: false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds, settings);
        (Owner, App) = (NpgsqlDataSource.Create(database), NpgsqlDataSource.Create(TheApp.On(database)));
        Rows = await Rows.OfAsync(Owner);
    }

    public async ValueTask DisposeAsync()
    {
        await Foyer.DisposeAsync();
        await App.DisposeAsync();
        await Owner.DisposeAsync();
    }
}

/// <summary>PostgreSQL's own say in whose rows are whose (step 10 of docs/design/homes-apart.md), asked table by table as Foyer's own user.</summary>
public sealed class PoliciesTests(APolicedHome at) : IClassFixture<APolicedHome>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<object?> AskAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>What PostgreSQL said when it refused. Empty when it didn't. Whatever was done is undone.</summary>
    private static async Task<string> RefusedAsync(NpgsqlConnection connection, string sql)
    {
        await using var undone = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, undone);
            await command.ExecuteNonQueryAsync(Ct);
            return "";
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    [Fact]
    public async Task Each_table_shows_a_home_its_own_rows_and_takes_no_others()
    {
        var (home, another) = (at.Foyer.Home, Guid.NewGuid());
        await using var owner = await at.Owner.OpenConnectionAsync(Ct);
        await using var app = await at.App.OpenConnectionAsync(Ct);
        // Foyer tidies as it starts, and what it was given was old.
        await at.Rows.FillAsync(home, MadeUpHome.Said, Ct);
        var wrong = new List<string>();
        Assert.True(at.Rows.Tables.Count > 150, $"Only {at.Rows.Tables.Count} tables were found.");
        foreach (var table in at.Rows.Tables)
        {
            var name = Rows.Quoted(table);
            var there = (long)(await AskAsync(owner, $"SELECT count(*) FROM {name}"))!;
            if (there == 0) wrong.Add($"{table} is empty, so this says nothing of it");
            foreach (var (said, whose, seen) in new[] { ("", "nobody", 0), (another.ToString(), "another home", 0), (home.ToString(), "its home", there) })
            {
                await AskAsync(app, $"SELECT set_config('{SaysTheHome.Setting}', '{said}', false)");
                if ((long)(await AskAsync(app, $"SELECT count(*) FROM {name}"))! != seen) wrong.Add($"{table} shows {whose} other than {seen} rows");
                if (await RefusedAsync(app, $"INSERT INTO {name} (household_id) VALUES ('{(said == home.ToString() ? another : home)}')") != PostgresErrorCodes.InsufficientPrivilege) wrong.Add($"{table} takes another home's row from {whose}");
                if (seen > 0) continue;
                await using var undone = await app.BeginTransactionAsync(Ct);
                await using var change = new NpgsqlCommand($"UPDATE {name} SET household_id = household_id", app, undone);
                if (await change.ExecuteNonQueryAsync(Ct) != 0) wrong.Add($"{table} lets {whose} change rows");
                change.CommandText = $"DELETE FROM {name}";
                if (await change.ExecuteNonQueryAsync(Ct) != 0) wrong.Add($"{table} lets {whose} delete rows");
            }

            if (await RefusedAsync(app, $"UPDATE {name} SET household_id = '{another}'") != PostgresErrorCodes.InsufficientPrivilege) wrong.Add($"{table} lets its home give rows away");
        }

        Assert.Empty(wrong);
    }

    /// <summary>The models and PostgreSQL agree which tables are a home's, so none was forgotten in either; and it's noticed when one has lost its policy, or has one that lets more through.</summary>
    [Fact]
    public async Task No_table_is_forgotten_and_a_policy_thats_gone_is_noticed_and_put_back()
    {
        var tables = at.Foyer.Front.Services.GetRequiredService<HomesTables>().BySchema;
        Assert.Equal(at.Rows.Tables.Order(StringComparer.Ordinal), tables.SelectMany(s => s.Value.Select(t => $"{s.Key}.{t}")).Order(StringComparer.Ordinal));
        await using var owner = await at.Owner.OpenConnectionAsync(Ct);
        async Task<List<string>> LacksAsync()
        {
            var lacks = new List<string>();
            foreach (var (schema, names) in tables) lacks.AddRange((await HomePolicies.LacksAsync(owner, schema, names, true, Ct)).Select(t => $"{schema}.{t}"));
            return lacks;
        }

        Assert.Empty(await LacksAsync());
        foreach (var (table, harm) in new[]
        {
            ("home.people", "ALTER TABLE home.people DISABLE ROW LEVEL SECURITY"), ("mise.recipes", "DROP POLICY home ON mise.recipes"), ("prospera.accounts", "ALTER POLICY home ON prospera.accounts USING (true)"),
            ("potager.beds", "CREATE POLICY more ON potager.beds USING (true)"), ("tablinum.things", "ALTER POLICY home ON tablinum.things WITH CHECK (true)"),
            ("feeding.SolidFoods", """ALTER POLICY home ON feeding."SolidFoods" TO postgres"""),
        })
        {
            await AskAsync(owner, harm);
            Assert.Equal([table], await LacksAsync());
            Assert.Contains(table.Split('.')[1], await HomePolicies.WhyOneHomeAsync(await at.App.OpenConnectionAsync(Ct), tables, Ct));
            if (table == "potager.beds") await AskAsync(owner, "DROP POLICY more ON potager.beds");
            foreach (var (schema, names) in tables) Assert.Empty(await HomePolicies.KeepAsync(owner, schema, names, true, Ct));
            Assert.Empty(await LacksAsync());
        }

        // And a start that has nothing to do touches nothing: nobody waits for it.
        const string Made = "SELECT md5(string_agg(c.oid || ' ' || c.xmin::text, ',' ORDER BY c.oid)) || (SELECT md5(string_agg(p.oid || ' ' || p.xmin::text, ',' ORDER BY p.oid)) FROM pg_policy p) FROM pg_class c WHERE c.relrowsecurity";
        var was = await AskAsync(owner, Made);
        foreach (var (schema, names) in tables) Assert.Empty(await HomePolicies.KeepAsync(owner, schema, names, true, Ct));
        Assert.Equal(was, await AskAsync(owner, Made));
    }

    /// <summary>The home is worked out once for a question, not once for each row.</summary>
    [Fact]
    public async Task A_question_asks_for_the_home_once()
    {
        await using var app = await at.App.OpenConnectionAsync(Ct);
        var asked = 0;
        app.Notice += (_, said) => asked += said.Notice.SqlState == "FY001" ? 1 : 0;
        await AskAsync(app, "SELECT count(*) FROM mise.recipe_ingredients");
        Assert.Equal(1, asked);
    }
}

/// <summary>What Foyer does with the policies as it starts, and the ways back.</summary>
public sealed class PolicedStartsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<long> OnAsync(NpgsqlDataSource data) => long.Parse((await Catalogue.AskAsync(data, "SELECT count(*) FROM pg_class WHERE relrowsecurity"))[0][0], System.Globalization.CultureInfo.InvariantCulture);

    private static async Task DoAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>What's left to stand in the way when the policies hold: looked at last, so nothing else does.</summary>
    private static string? OnlyMixed => Whose.Both.Count == 0 ? null : $"Some tables hold a home's rows beside the installation's: {string.Join(", ", Whose.Both.Keys.Order(StringComparer.Ordinal))}.";

    /// <summary>As the owner, as a superuser, or with a table that lacks its policy or can't have one yet, it's one home and no more.</summary>
    [Fact]
    public async Task Only_a_user_whom_the_policies_hold_may_have_a_second_home()
    {
        static async Task<Exception?> SecondAsync(Arrangement foyer)
        {
            var homes = foyer.Front.Services.GetRequiredService<Homes>();
            homes.HoldMoreInTests(_ => null, unheld: false);
            return await Record.ExceptionAsync(() => homes.BeginAsync(foyer.Front.Services, "Another", Ct));
        }

        var database = await services.NewDatabaseAsync();
        await using (var super = await Arrangement.StartOnAsync(database, services, split: false, null, null, null, Arrangement.AsOneUser(database)))
            Assert.Contains("whom nothing there keeps from any row", Assert.IsType<InvalidOperationException>(await SecondAsync(super)).Message);

        // One user that isn't a superuser, as most have, makes everything and changes it, with every real part.
        var (theirs, user) = (await services.NewDatabaseAsync(), "owner_" + Guid.NewGuid().ToString("N"));
        await using (var data = NpgsqlDataSource.Create(theirs)) await DoAsync(data, $"CREATE ROLE {user} LOGIN PASSWORD 'made-up'; ALTER DATABASE {new NpgsqlConnectionStringBuilder(theirs).Database} OWNER TO {user}");
        theirs = new NpgsqlConnectionStringBuilder(theirs) { Username = user, Password = "made-up" }.ConnectionString;
        await using (var alone = await Arrangement.StartOnAsync(theirs, services, split: false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds, Arrangement.AsOneUser(theirs)))
            Assert.Contains("as the owner of its tables", Assert.IsType<InvalidOperationException>(await SecondAsync(alone)).Message);

        // The same database with a second user, which is all that step 11 asks of a home.
        await using var two = await Arrangement.StartOnAsync(theirs, services, split: false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds);
        // But for the tables that hold both kinds of row. Once they're split this is null, and a second home is let in.
        Assert.Equal(OnlyMixed, two.Front.Services.GetRequiredService<Homes>().WhyOne);
        Assert.EndsWith(OnlyMixed!, Assert.IsType<InvalidOperationException>(await SecondAsync(two)).Message, StringComparison.Ordinal);
    }

    /// <summary>The setting, the command, and that neither deletes anything.</summary>
    [Fact]
    public async Task They_can_be_turned_off_and_on_again()
    {
        var database = await services.NewDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(database);
        long on;
        await using (var foyer = await Arrangement.StartOnAsync(database, services, split: false, null, null, null))
        {
            on = await OnAsync(data);
            Assert.True(on > 30, $"Only {on} tables had one.");
            var said = new StringWriter();
            Assert.Equal(0, await DatabaseCommand.RunAsync(foyer.Front, migrate: false, said, Ct));
            Assert.Contains($"Turned off on {on} tables.", said.ToString());
            Assert.Contains("Policies__On=false", said.ToString());
            Assert.Equal(0, await OnAsync(data));
        }

        await using (await Arrangement.StartOnAsync(database, services, split: false, null, null, null)) Assert.Equal(on, await OnAsync(data));
        await using (await Arrangement.StartOnAsync(database, services, split: false, null, null, null, "--Policies:On=false")) Assert.Equal(0, await OnAsync(data));
        await using var again = await Arrangement.StartOnAsync(database, services, split: false, null, null, null);
        Assert.Equal(on, await OnAsync(data));

        await SecondHome.BeginAsync(again, "Another", Ct);
        var refused = new StringWriter();
        Assert.Equal(1, await DatabaseCommand.RunAsync(again.Front, migrate: false, refused, Ct));
        Assert.Contains("more than one home", refused.ToString());
        Assert.Equal(on, await OnAsync(data));
    }

    /// <summary>A server without the owner's password starts on what "foyer migrate" made, and says so where it hasn't run.</summary>
    [Fact]
    public async Task A_server_without_the_owners_password_changes_no_table()
    {
        var database = await services.NewDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(database);
        string[] without = ["--ConnectionStrings:foyer-owner="];
        await using (await Arrangement.StartOnAsync(database, services, split: false, null, null, null)) { }
        await using (var app = await Arrangement.StartOnAsync(database, services, split: false, null, null, null, without))
        {
            Assert.Equal(OnlyMixed, app.Front.Services.GetRequiredService<Homes>().WhyOne);
            var said = new StringWriter();
            Assert.Equal(1, await DatabaseCommand.RunAsync(app.Front, migrate: false, said, Ct));
            Assert.Contains("ConnectionStrings:foyer-owner", said.ToString());
        }

        await DoAsync(data, "DELETE FROM home.__migrations WHERE \"MigrationId\" = (SELECT max(\"MigrationId\") FROM home.__migrations)");
        var old = await Assert.ThrowsAsync<InvalidOperationException>(() => Arrangement.StartOnAsync(database, services, split: false, null, null, null, without));
        Assert.Contains("foyer migrate", old.Message);
    }

    /// <summary>A table that's in use is waited for a second at a time, so that whoever comes after isn't held up, and is left for the next start.</summary>
    [Fact]
    public async Task A_table_in_use_holds_nobody_up()
    {
        await using var data = NpgsqlDataSource.Create(await services.NewDatabaseAsync());
        await DoAsync(data, "CREATE SCHEMA made; CREATE TABLE made.one (household_id uuid NOT NULL); CREATE TABLE made.two (household_id uuid NOT NULL)");
        await using var reads = await data.OpenConnectionAsync(Ct);
        await using var reading = await reads.BeginTransactionAsync(Ct);
        await using (var ask = new NpgsqlCommand("SELECT count(*) FROM made.one", reads, reading)) await ask.ExecuteScalarAsync(Ct);

        await using var owner = await data.OpenConnectionAsync(Ct);
        var keeping = HomePolicies.KeepAsync(owner, "made", ["one", "two"], true, Ct);
        var longest = TimeSpan.Zero;
        while (!keeping.IsCompleted)
        {
            var since = Stopwatch.GetTimestamp();
            await DoAsync(data, "INSERT INTO made.one VALUES (gen_random_uuid())");
            if (Stopwatch.GetElapsedTime(since) is var took && took > longest) longest = took;
            await Task.Delay(20, Ct);
        }

        Assert.Equal(["made.one"], await keeping);
        Assert.InRange(longest, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.Equal(1, await OnAsync(data));
        await reading.RollbackAsync(Ct);
        Assert.Empty(await HomePolicies.KeepAsync(owner, "made", ["one", "two"], true, Ct));
        Assert.Equal(2, await OnAsync(data));
    }

    /// <summary>What forgot its home finds nothing, and the log says it's Foyer's fault and which table: with two users, and with one as well.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_forgot_its_home_finds_nothing_and_the_log_says_so(bool oneUser)
    {
        var log = new Kept();
        var database = await services.NewDatabaseAsync();
        await using var foyer = await Arrangement.StartOnAsync(database, services, split: false, null, null, s =>
        {
            Arrangement.NoRounds(s);
            s.AddSingleton<ILoggerProvider>(log);
        }, ["--Logging:LogLevel:Foyer=Warning", .. oneUser ? Arrangement.AsOneUser(database) : []]);
        // Starting, and a round of its own work, forgets none.
        Assert.DoesNotContain(log.Lines, l => l.Contains("for no home", StringComparison.Ordinal));
        using var nobody = CurrentHome.None();
        await using var scope = foyer.Servers[0].Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        Assert.False(await db.Memberships.AnyAsync(Ct));
        Assert.Contains(log.Lines, l => l.Contains("HomeDbContext was asked for no home", StringComparison.Ordinal));
        if (oneUser) return;
        await db.Database.OpenConnectionAsync(Ct);
        await using var byHand = db.CommandOfItsOwn("SELECT count(*) FROM home.memberships");
        Assert.Equal(0L, await byHand.ExecuteScalarAsync(Ct));
        Assert.Contains(log.Lines, l => l.Contains("home.memberships was asked for no home", StringComparison.Ordinal));
    }

    /// <summary>The backup of the guide, as whoever owns the tables, has every home's rows, and comes back with the policies on. As Foyer's own user it fails aloud, and doesn't leave rows out.</summary>
    [Fact]
    public async Task A_backup_has_everything_and_comes_back_as_it_was()
    {
        var (database, _) = await MadeUpHome.CopyAsync(services);
        await using var data = NpgsqlDataSource.Create(database);
        await using (await Arrangement.StartOnAsync(database, services, split: false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds)) { }
        var (from, to) = (data.ConnectionString, await services.NewDatabaseAsync());
        static string NameOf(string said) => new NpgsqlConnectionStringBuilder(said).Database!;
        var (code, _, wrong) = await services.InPostgresAsync($"PGPASSWORD=made-up pg_dump -h 127.0.0.1 -U {TheApp.Name} -Fc {NameOf(from)} > /tmp/not.dump");
        Assert.NotEqual(0, code);
        Assert.Contains("row-level security", wrong);
        (code, _, wrong) = await services.InPostgresAsync($"pg_dump -U postgres -Fc {NameOf(from)} > /tmp/{NameOf(from)}.dump && pg_restore -U postgres -d {NameOf(to)} --exit-on-error < /tmp/{NameOf(from)}.dump");
        Assert.True(code == 0, wrong);

        await using var back = NpgsqlDataSource.Create(to);
        var rows = await Rows.OfAsync(data);
        var count = string.Join(" UNION ALL ", rows.Tables.Select(t => $"SELECT '{t}', count(*)::text FROM {Rows.Quoted(t)}")) + " ORDER BY 1";
        Assert.Equal((await Catalogue.AskAsync(data, count)).Select(r => $"{r[0]} {r[1]}"), (await Catalogue.AskAsync(back, count)).Select(r => $"{r[0]} {r[1]}"));
        Assert.Equal(rows.Tables.Count, await OnAsync(back));
        // It starts there, as it did where it came from.
        await using var foyer = await Arrangement.StartOnAsync(to, services, split: false, MadeUpHome.Parts, MadeUpHome.Real, Arrangement.NoRounds);
        Assert.Equal(OnlyMixed, foyer.Front.Services.GetRequiredService<Homes>().WhyOne);
    }

    private sealed class Kept : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue(formatter(state, exception));
        public void Dispose() { }
    }
}
