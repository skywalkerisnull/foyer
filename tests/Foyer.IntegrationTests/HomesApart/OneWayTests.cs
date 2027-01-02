using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// One way to the database, which says the home with every question (ADR-0028, step 3 of docs/design/homes-apart.md). Two small parts, whose tables have the same name, hold things of many homes
/// under a policy, and are asked as a user for whom policies hold.
/// </summary>
public sealed class OneWayTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid A = Home(1), B = Home(2);

    private static Guid Home(int n) => Guid.Parse($"0199e000-0000-7000-8000-{n:x12}");

    public sealed class Thing
    {
        public Guid Id { get; set; } = Guid.CreateVersion7();
        public Guid HomeId { get; set; }
        public required string Name { get; set; }
        public int Count { get; set; }
    }

    private static void Model(ModelBuilder model) => model.Entity<Thing>(e =>
    {
        e.ToTable("things");
        e.Property(t => t.HomeId).HasDefaultValueSql("nullif(current_setting('foyer.household', true), '')::uuid");
        e.HasIndex(t => new { t.HomeId, t.Name }).IsUnique();
    });

    public sealed class Kept(DbContextOptions<Kept> options) : PartDbContext(options)
    {
        // Its home is a column of its own.
        public override bool HasNoHomeYet(Type row) => true;
        protected override void OnPartModelCreating(ModelBuilder modelBuilder) => Model(modelBuilder);
    }

    public sealed class Other(DbContextOptions<Other> options) : PartDbContext(options)
    {
        // Its home is a column of its own.
        public override bool HasNoHomeYet(Type row) => true;
        protected override void OnPartModelCreating(ModelBuilder modelBuilder) => Model(modelBuilder);
    }

    /// <summary>"kept" and "other", each with these homes' things: "a" counts 1 in the first and 2 in the other, and there are as many besides as are asked for.</summary>
    private async Task<ServiceProvider> MadeAsync(int homes, int pool, int besides = 0, string more = "", ISettings? chosen = null)
    {
        var database = await services.NewDatabaseAsync();
        var app = "app_" + Guid.NewGuid().ToString("N");
        await using (var owner = new NpgsqlConnection(database))
        {
            await owner.OpenAsync(Ct);
            var tables = string.Concat(new[] { ("kept", 1), ("other", 2) }.Select(s => $"""
                CREATE SCHEMA {s.Item1};
                CREATE TABLE {s.Item1}.things ("Id" uuid PRIMARY KEY, "HomeId" uuid NOT NULL DEFAULT nullif(current_setting('foyer.household', true), '')::uuid, "Name" text NOT NULL, "Count" int NOT NULL, UNIQUE ("HomeId", "Name"));
                INSERT INTO {s.Item1}.things SELECT gen_random_uuid(), ('0199e000-0000-7000-8000-' || lpad(to_hex(h), 12, '0'))::uuid, CASE n WHEN 0 THEN 'a' ELSE 'b' || n END, {s.Item2} FROM generate_series(1, {homes}) h, generate_series(0, {besides}) n;
                ALTER TABLE {s.Item1}.things ENABLE ROW LEVEL SECURITY;
                CREATE POLICY home ON {s.Item1}.things USING ("HomeId" = (SELECT nullif(current_setting('foyer.household', true), '')::uuid));
                GRANT USAGE ON SCHEMA {s.Item1} TO {app};
                GRANT ALL ON {s.Item1}.things TO {app};
                """));
            await using var make = new NpgsqlCommand($"CREATE ROLE {app} LOGIN PASSWORD 'made-up'; {tables} ANALYZE", owner);
            await make.ExecuteNonQueryAsync(Ct);
        }

        var said = new NpgsqlConnectionStringBuilder(database) { Username = app, Password = "made-up", MaxPoolSize = pool, Timeout = 60 }.ConnectionString + more;
        return new ServiceCollection().AddSingleton<ISettings>(chosen ?? new Chosen()).AddSingleton(_ => ModuleDatabase.Pool(said)).AddModuleDatabaseOfItsOwn<Kept>("kept").AddModuleDatabaseOfItsOwn<Other>("other").BuildServiceProvider();
    }

    private static async Task<List<Guid>> HomesAsync(DbContext db) => await db.Set<Thing>().Select(t => t.HomeId).Distinct().ToListAsync(Ct);

    /// <summary>However it's asked, PostgreSQL itself ends a question that goes on and on: one nobody waits for any more as well. One with a longer time of its own keeps it, and a connection forgets it.</summary>
    [Fact, Setting("home.question_longest")]
    public async Task A_question_without_end_is_ended_by_the_database()
    {
        var chosen = new Chosen();
        await using var made = await MadeAsync(1, 1, chosen: chosen);
        using var home = CurrentHome.Be(A);
        async Task<string> HoldsAsync(TimeSpan? within = null)
        {
            await using var scope = made.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<Kept>();
            if (within is { } time) db.Database.SetCommandTimeout(time);
            return await db.Database.SqlQuery<string>($"SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync(Ct);
        }

        Assert.Equal("0", await HoldsAsync());
        chosen.With(DatabaseSettings.QuestionLongest, 1);
        Assert.Equal("1s", await HoldsAsync());
        Assert.Equal("1min", await HoldsAsync(TimeSpan.FromMinutes(1)));
        await using (var scope = made.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Kept>();
            async Task EndedAsync(Func<Task> ask)
            {
                var began = System.Diagnostics.Stopwatch.StartNew();
                var ended = await Record.ExceptionAsync(ask);
                Assert.Equal(PostgresErrorCodes.QueryCanceled, (ended as PostgresException ?? ended?.InnerException as PostgresException)?.SqlState);
                Assert.InRange(began.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(8));
            }

            await EndedAsync(() => db.Database.ExecuteSqlAsync($"SELECT pg_sleep(20)", Ct));
            await EndedAsync(() => db.Set<Thing>().FromSql($"SELECT t.* FROM things t, pg_sleep(20)").ToListAsync(Ct));
            await EndedAsync(async () =>
            {
                await db.Database.OpenConnectionAsync(Ct);
                await using var own = db.CommandOfItsOwn("SELECT pg_sleep(20)");
                await own.ExecuteNonQueryAsync(Ct);
            });
            // What it said is no reason for the next to fail.
            Assert.Equal(1, await db.Set<Thing>().CountAsync(Ct));
        }

        chosen.With(DatabaseSettings.QuestionLongest, 0);
        Assert.Equal("0", await HoldsAsync());
    }

    /// <summary>A connection as the next to have it finds it, and nobody says anything.</summary>
    private static async Task<string> FoundAsync(IServiceProvider from)
    {
        await using var ask = from.GetRequiredService<NpgsqlDataSource>().CreateCommand("""
            SELECT coalesce(current_setting('foyer.household', true), '') || '|' || (SELECT count(*) FROM pg_listening_channels()) || '|' || (SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND pid = pg_backend_pid())
            """);
        return (string)(await ask.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task However_it_is_asked_a_home_finds_and_changes_its_own()
    {
        await using var made = await MadeAsync(2, 2);
        foreach (var home in new[] { A, B })
        {
            await using var scope = made.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<Kept>();
            using var _ = CurrentHome.Be(home);
            Assert.Equal([home], await HomesAsync(db));
            Assert.Equal(1, await db.Set<Thing>().CountAsync(Ct));
            // Not awaited, as a few still do.
#pragma warning disable xUnit1051, CA1849, VSTHRD103
            Assert.Equal([home], db.Set<Thing>().Select(t => t.HomeId).ToList());
            db.Add(new Thing { Name = "now" });
            Assert.Equal(1, db.SaveChanges());
#pragma warning restore xUnit1051, CA1849, VSTHRD103
            db.Add(new Thing { Name = "one" });
            Assert.Equal(1, await db.SaveChangesAsync(Ct));
            for (var i = 0; i < 50; i++) db.Add(new Thing { Name = "many" + i });
            Assert.Equal(50, await db.SaveChangesAsync(Ct));
            Assert.All(db.Set<Thing>().Local, t => Assert.Equal(home, t.HomeId));
            foreach (var thing in db.Set<Thing>().Local) thing.Count = 7;
            Assert.Equal(52, await db.SaveChangesAsync(Ct));
            Assert.Equal(53, await db.Set<Thing>().ExecuteUpdateAsync(s => s.SetProperty(t => t.Count, 9), Ct));
            Assert.Equal(49, await db.Set<Thing>().Where(t => t.Name.StartsWith("many") && t.Name != "many0").ExecuteDeleteAsync(Ct));
            // Foyer's own words for what EF Core has none for.
            Assert.Equal(1, await db.UpsertAsync(new Thing { Name = "one", HomeId = home, Count = 11 }, Ct, on: t => new { t.HomeId, t.Name }, change: t => t.Count));
            Assert.Equal(0, await db.InsertMissingAsync(new Thing { Name = "one", HomeId = home }, Ct));
            await using (await db.Database.BeginTransactionAsync(Ct))
            {
                await db.TakeTurnAsync("one way", Ct);
                Assert.Equal(11, (await db.Set<Thing>().Where(t => t.Name == "one").ForUpdate().AsNoTracking().SingleAsync(Ct)).Count);
            }

            // SQL by hand: with a value, one that changes something, and one EF Core doesn't see.
            Assert.Equal([home], await db.Database.SqlQuery<Guid>($"""SELECT "HomeId" AS "Value" FROM things WHERE "Name" = {"one"}""").ToListAsync(Ct));
            Assert.Equal(4, await db.Database.ExecuteSqlAsync($"""UPDATE things SET "Count" = {3}""", Ct));
            await db.Database.OpenConnectionAsync(Ct);
            await using (var own = db.CommandOfItsOwn("SELECT count(*) FROM things")) Assert.Equal(4L, await own.ExecuteScalarAsync(Ct));
            await db.Database.CloseConnectionAsync();
            var other = scope.ServiceProvider.GetRequiredService<Other>();
            Assert.Equal(2, (await other.Set<Thing>().SingleAsync(Ct)).Count);
        }

        await using (var scope = made.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Kept>();
            using var _ = CurrentHome.None();
            Assert.Empty(await HomesAsync(db));
            Assert.Equal(0, await db.Set<Thing>().ExecuteDeleteAsync(Ct));
            db.Add(new Thing { Name = "nobody's" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }

        // Another's can't be put in, whatever is said of it.
        await using (var scope = made.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Kept>();
            using var _ = CurrentHome.Be(A);
            db.Add(new Thing { Name = "x", HomeId = B });
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ((await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct))).InnerException as PostgresException)?.SqlState);
        }

        Assert.Equal("|0|0", await FoundAsync(made));
    }

    [Theory]
    [InlineData(";No Reset On Close=true")]
    [InlineData(";Include Error Detail=true")]
    public async Task A_connection_string_cannot_have_a_home_stay_on_a_connection(string more)
    {
        await using var made = await MadeAsync(1, 1, more: more);
        using (CurrentHome.Be(A))
        {
            await using var scope = made.CreateAsyncScope();
            Assert.Equal([A], await HomesAsync(scope.ServiceProvider.GetRequiredService<Kept>()));
        }

        Assert.Equal("|0|0", await FoundAsync(made));
        await using var jit = made.GetRequiredService<NpgsqlDataSource>().CreateCommand("SHOW jit");
        Assert.Equal("off", await jit.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Five_hundred_homes_ask_twenty_thousand_questions_over_six_connections()
    {
        await using var made = await MadeAsync(500, 6);
        var wrong = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 20_000), new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = Ct }, async (i, ct) =>
        {
            var home = Home(i % 500 + 1);
            using var _ = CurrentHome.Be(home);
            await using var scope = made.CreateAsyncScope();
            DbContext db = i % 3 == 0 ? scope.ServiceProvider.GetRequiredService<Other>() : scope.ServiceProvider.GetRequiredService<Kept>();
            var found = await db.Set<Thing>().AsNoTracking().ToListAsync(ct);
            if (found is not [{ Name: "a" } one] || one.HomeId != home || one.Count != (i % 3 == 0 ? 2 : 1)) wrong.Add($"{home}: {string.Join(", ", found.Select(t => $"{t.HomeId} {t.Count}"))}");
        });
        Assert.Empty(wrong);
    }

    /// <summary>All that can go wrong at once, over few connections. Nobody ever finds another home's things, or a connection that somebody left something on.</summary>
    [Fact]
    public async Task Whatever_breaks_off_half_way_no_home_gets_anothers()
    {
        await using var made = await MadeAsync(30, 4, besides: 400);
        var (wrong, did) = await MixAsync(made, TimeSpan.FromSeconds(15), (scope, other) => other ? scope.GetRequiredService<Other>() : scope.GetRequiredService<Kept>());
        Assert.True(wrong.IsEmpty, $"{wrong.Count} wrong, such as:\n" + string.Join('\n', wrong.Take(10)));
        Assert.Equal(Kinds, did.Keys.Order());
    }

    /// <summary>
    /// The way it was first planned, which looks as if it saved something: once after a connection opens, and again when EF Core tells of something undone. It costs no less, and gives one home another's
    /// things. This is here so that nobody brings it back, and to show that the test above would notice.
    /// </summary>
    [Fact]
    public async Task Saying_it_once_for_a_connection_mixes_homes_up()
    {
        await using var made = await MadeAsync(30, 4, besides: 400);
        var data = made.GetRequiredService<NpgsqlDataSource>();
        var (wrong, _) = await MixAsync(made, TimeSpan.FromSeconds(4), (_, other) => other
            ? new Other(new DbContextOptionsBuilder<Other>().UseNpgsql(data).AddInterceptors(new SaysItOnce("other")).Options) : new Kept(new DbContextOptionsBuilder<Kept>().UseNpgsql(data).AddInterceptors(new SaysItOnce("kept")).Options));
        Assert.Contains(wrong, w => w.StartsWith("another's", StringComparison.Ordinal));
        Assert.Contains(wrong, w => w.StartsWith("nothing", StringComparison.Ordinal));
    }

    private static readonly string[] Kinds =
        ["a copy left half done", "a transaction dropped", "another home while it's open", "cancelled", "cancelled while it works", "cut off", "left half read", "locks kept and listening", "out of time", "read", "saved, refused, and on", "two parts on one connection", "undone, and on"];

    private static async Task<(ConcurrentBag<string> Wrong, ConcurrentDictionary<string, int> Did)> MixAsync(IServiceProvider made, TimeSpan howLong, Func<IServiceProvider, bool, DbContext> make)
    {
        var (wrong, did, clock) = (new ConcurrentBag<string>(), new ConcurrentDictionary<string, int>(), Stopwatch.StartNew());
        await Task.WhenAll(Enumerable.Range(0, 24).Select(n => Task.Run(async () =>
        {
            // The same each time, as far as what's asked goes.
            var chance = new Random(n);
            for (var turn = n; clock.Elapsed < howLong; turn++)
            {
                var what = Kinds[turn % Kinds.Length];
                // These two are slow, or leave a connection to be made again.
                if (what is "out of time" or "cut off" && chance.Next(6) > 0) continue;
                Guid? home = chance.Next(8) == 0 ? null : Home(chance.Next(30) + 1);
                await OnceAsync(what, home, chance);
                did.AddOrUpdate(what, 1, (_, k) => k + 1);
                // Only now, when it has given its own back: everybody holding one and waiting for another would wait for ever.
                var left = await FoundAsync(made);
                if (left != "|0|0") wrong.Add($"left on a connection after {what}: {left}");
            }
        }, Ct)));
        return (wrong, did);

        async Task OnceAsync(string what, Guid? home, Random chance)
        {
            using var _ = home is { } one ? CurrentHome.Be(one) : CurrentHome.None();
            await using var scope = made.CreateAsyncScope();
            await using var db = make(scope.ServiceProvider, chance.Next(2) == 0);

            async Task RightAsync(DbContext at, Guid? whose, string when)
            {
                var found = await HomesAsync(at);
                if (found.Any(h => h != whose)) wrong.Add($"another's: {what}, {when}: {string.Join(", ", found)} for {whose}");
                else if (found.Count == 0 && whose is not null) wrong.Add($"nothing: {what}, {when}");
            }

            try
            {
                switch (what)
                {
                    case "read":
                        await RightAsync(db, home, "");
                        break;
                    case "left half read":
                        await foreach (var thing in db.Set<Thing>().AsNoTracking().AsAsyncEnumerable().WithCancellation(Ct))
                        {
                            if (thing.HomeId != home) wrong.Add($"another's: {what}");
                            break;
                        }

                        break;
                    case "cancelled":
                        using (var soon = new CancellationTokenSource(TimeSpan.FromMicroseconds(chance.Next(1, 3000)))) await db.Set<Thing>().AsNoTracking().ToListAsync(soon.Token);
                        break;
                    case "cancelled while it works":
                        using (var soon = new CancellationTokenSource(chance.Next(5, 40))) await db.Database.ExecuteSqlRawAsync("SELECT pg_sleep(1)", soon.Token);
                        break;
                    case "out of time":
                        db.Database.SetCommandTimeout(1);
                        await db.Database.ExecuteSqlRawAsync("SELECT pg_sleep(3)", Ct);
                        break;
                    case "cut off":
                        await db.Database.ExecuteSqlRawAsync("SELECT pg_terminate_backend(pg_backend_pid())", Ct);
                        break;
                    case "undone, and on":
                        await using (var all = await db.Database.BeginTransactionAsync(Ct))
                        {
                            await RightAsync(db, home, "begun");
                            await all.CreateSavepointAsync("here", Ct);
                            await RefusedAsync(db);
                            await all.RollbackToSavepointAsync("here", Ct);
                            await RightAsync(db, home, "back at the savepoint");
                            await all.RollbackAsync(Ct);
                        }

                        await RightAsync(db, home, "undone");
                        break;
                    case "a transaction dropped":
                        await db.Database.OpenConnectionAsync(Ct);
                        await using (await db.Database.BeginTransactionAsync(Ct)) await RightAsync(db, home, "begun");
                        await RightAsync(db, home, "dropped");
                        break;
                    case "another home while it's open":
                        await db.Database.OpenConnectionAsync(Ct);
                        await RightAsync(db, home, "first");
                        var next = Home(chance.Next(30) + 1);
                        using (CurrentHome.Be(next)) await RightAsync(db, next, "the other");
                        using (CurrentHome.None()) await RightAsync(db, null, "none");
                        await RefusedAsync(db);
                        await RightAsync(db, home, "the first again");
                        break;
                    case "saved, refused, and on":
                        if (home is null) break;
                        var tag = Guid.NewGuid().ToString("N");
                        await using (var all = await db.Database.BeginTransactionAsync(Ct))
                        {
                            db.Add(new Thing { Name = tag });
                            await db.SaveChangesAsync(Ct);
                            for (var i = 0; i < 5; i++) db.Add(new Thing { Name = tag + i });
                            await db.SaveChangesAsync(Ct);
                            var twice = new Thing { Name = tag };
                            db.Add(twice);
                            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
                            db.Entry(twice).State = EntityState.Detached;
                            db.Add(new Thing { Name = tag + "last" });
                            await db.SaveChangesAsync(Ct);
                            if (db.Set<Thing>().Local.Count != 7 || db.Set<Thing>().Local.Any(t => t.HomeId != home)) wrong.Add($"another's: {what}");
                            if (await db.Set<Thing>().Where(t => t.Name.StartsWith(tag)).ExecuteUpdateAsync(s => s.SetProperty(t => t.Count, 5), Ct) != 7) wrong.Add($"nothing: {what}");
                        }

                        break;
                    case "two parts on one connection":
                        await db.Database.OpenConnectionAsync(Ct);
                        await using (var all = await db.Database.BeginTransactionAsync(Ct))
                        {
                            await using var second = make(scope.ServiceProvider, db is Kept);
                            second.Database.SetDbConnection(db.Database.GetDbConnection());
                            await second.Database.UseTransactionAsync(all.GetDbTransaction(), Ct);
                            var theirs = Home(chance.Next(30) + 1);
                            for (var i = 0; i < 2; i++)
                            {
                                await RightAsync(db, home, "the one");
                                using (CurrentHome.Be(theirs)) await RightAsync(second, theirs, "the other");
                            }
                        }

                        break;
                    case "a copy left half done":
                        await db.Database.OpenConnectionAsync(Ct);
                        await RightAsync(db, home, "before");
                        using (var copy = await ((NpgsqlConnection)db.Database.GetDbConnection()).BeginTextExportAsync($"""COPY (SELECT "HomeId" FROM {(db is Kept ? "kept" : "other")}.things) TO STDOUT""", Ct))
                        {
                            if (home is not null && await copy.ReadLineAsync(Ct) != home.ToString()) wrong.Add($"another's: {what}");
                        }

                        await RightAsync(db, home, "after");
                        break;
                    case "locks kept and listening":
                        await db.Database.OpenConnectionAsync(Ct);
                        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({chance.Next()})", Ct);
                        await db.Database.ExecuteSqlRawAsync("LISTEN one_way", Ct);
                        break;
                }
            }
            catch (Exception e) when (what is "cancelled" or "cancelled while it works" or "out of time" or "cut off" && e is OperationCanceledException or DbException or InvalidOperationException or TimeoutException)
            {
            }
            catch (Exception e) when (!Ct.IsCancellationRequested)
            {
                // A table that isn't found: nobody said where to look, and so not which home either.
                wrong.Add($"{(e.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable } ? "nothing" : "failed")}: {what}: {e.GetBaseException().Message}");
            }
        }

        static async Task RefusedAsync(DbContext db)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("SELECT 1 / 0", Ct));
            Assert.Equal(PostgresErrorCodes.DivisionByZero, refused.SqlState);
        }
    }

    private sealed class SaysItOnce(string schema) : DbCommandInterceptor, IDbConnectionInterceptor, IDbTransactionInterceptor
    {
        private bool said;

        private async Task SayAsync(DbCommand command)
        {
            if (said) return;
            await using var first = command.Connection!.CreateCommand();
            (first.Transaction, first.CommandText) = (command.Transaction, $"SET foyer.household TO '{CurrentHome.IdOrNone}'; SET search_path TO {schema}");
            await first.ExecuteNonQueryAsync(Ct);
            said = true;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await SayAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await SayAsync(command);
            return result;
        }

        private Task Again()
        {
            said = false;
            return Task.CompletedTask;
        }

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default) => Again();
        public Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default) => Again();
        public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) => Again();
        public Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default) => Again();
    }

    [DbContext(typeof(Migrated)), Migration("20270102000000_Alone")]
    public sealed class Alone : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            migrationBuilder.Sql("CREATE TABLE things (id int); INSERT INTO things SELECT count(*) FROM pg_stat_activity WHERE pid = pg_backend_pid() AND coalesce(current_setting('foyer.household', true), '') = ''");
            // PostgreSQL takes this only by itself, with nothing beside it in the message.
            migrationBuilder.Sql("CREATE INDEX CONCURRENTLY things_id ON things (id)", suppressTransaction: true);
        }
    }

    public sealed class Migrated(DbContextOptions<Migrated> options) : PartDbContext(options)
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
        protected override void OnPartModelCreating(ModelBuilder modelBuilder)
        {
        }
    }

    [Fact]
    public async Task Tables_are_made_as_their_owner_in_the_parts_schema_and_for_no_home()
    {
        var database = await services.NewDatabaseAsync();
        // One connection in the pool, and it isn't needed.
        await using var made = new ServiceCollection().AddSingleton(_ => ModuleDatabase.Pool(new NpgsqlConnectionStringBuilder(database) { MaxPoolSize = 1, Timeout = 5 }.ConnectionString)).AddModuleDatabaseOfItsOwn<Migrated>("made").BuildServiceProvider();
        await using var busy = await made.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(Ct);
        using var _ = CurrentHome.Be(A);
        await ModuleDatabase.MigrateItsOwnAsync<Migrated>(made, "made", Ct);
        await using var ask = new NpgsqlCommand("SELECT (SELECT id FROM made.things) || ' ' || (SELECT count(*) FROM pg_indexes WHERE schemaname = 'made' AND indexname = 'things_id') || ' ' || (SELECT count(*) FROM made.\"__EFMigrationsHistory\")", busy);
        Assert.Equal("1 1 1", await ask.ExecuteScalarAsync(Ct));
    }

    /// <summary>
    /// Every page that takes nothing in its address, with two connections for all of Foyer and two people looking. A page that held one while it opened another would have both wait for ever
    /// for the other's, and be told that there are none.
    /// </summary>
    [Fact]
    public async Task Two_people_look_at_every_page_with_two_connections()
    {
        var database = new NpgsqlConnectionStringBuilder(await services.NewDatabaseAsync()) { MaxPoolSize = 2, Timeout = 5 }.ConnectionString;
        await using var foyer = await Arrangement.StartOnAsync(database, services, false, ["mise", "prospera", "potager", "tablinum", "feeding"],
            () => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, "--Home:FirstIn=alex");
        using var alex = await foyer.SignInAsync("alex");
        var pages = ((IEndpointRouteBuilder)foyer.Front).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.Parameters.Count == 0 && e.Metadata.GetMetadata<Microsoft.AspNetCore.Components.Endpoints.ComponentTypeMetadata>() is not null)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/')).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.True(pages.Count > 80, $"Only {pages.Count} pages were found.");
        var failed = new ConcurrentBag<string>();
        // A part that got none is only said not to answer, so each time is counted where it happens.
        void Exhausted(object? _, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is NpgsqlException { Message: var why } && why.Contains("exhausted", StringComparison.Ordinal) && why.Contains("(currently 2)", StringComparison.Ordinal)) failed.Add(why);
        }

        AppDomain.CurrentDomain.FirstChanceException += Exhausted;
        using var after = new Undone(() => AppDomain.CurrentDomain.FirstChanceException -= Exhausted);
        // From both ends, so that it's not the same page for both.
        await Task.WhenAll(new[] { pages, [.. pages.AsEnumerable().Reverse()] }.Select(async all =>
        {
            foreach (var page in all)
            {
                using var answer = await alex.GetAsync(page, Ct);
                if (answer.StatusCode >= HttpStatusCode.InternalServerError) failed.Add($"{page}: {(int)answer.StatusCode}");
            }
        }));
        Assert.Empty(failed);
    }

    private sealed class Undone(Action how) : IDisposable
    {
        public void Dispose() => how();
    }
}
