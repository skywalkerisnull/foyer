using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// One account that's an adult in one home and a child in another (ADR-0028, step 7 of docs/design/homes-apart.md): what one home allows is nothing in the other, whichever was asked last. The tables have the home and its
/// policy put in by hand, as steps 6 and 10 will, and are asked as a user for whom policies hold.
/// </summary>
public sealed class OneAccountTwoHomesTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid A = Guid.Parse("0199e000-0000-7000-8000-00000000000a"), B = Guid.Parse("0199e000-0000-7000-8000-00000000000b");
    private static readonly string[] Tables = ["people", "person_access", "sign_ins", "parts"];

    private sealed class Clock : TimeProvider
    {
        private long by;
        public void On(TimeSpan time) => by += time.Ticks;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(by);
        public override long GetTimestamp() => base.GetTimestamp() + by * (TimestampFrequency / TimeSpan.TicksPerSecond);
    }

    private static ClaimsPrincipal Alex(string role) => new(new ClaimsIdentity([new("sub", "one-account"), new("name", "Alex"), new(Roles.ClaimType, role)], "test"));

    private async Task<(ServiceProvider Services, NpgsqlDataSource Owner)> MadeAsync()
    {
        var database = await services.NewDatabaseAsync();
        await using (var owner = new ServiceCollection().AddSingleton(_ => ModuleDatabase.Pool(database)).AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema).BuildServiceProvider())
        {
            await ModuleDatabase.MigrateAsync<HomeDbContext>(owner, Ct);
        }

        var app = "app_" + Guid.NewGuid().ToString("N");
        var data = NpgsqlDataSource.Create(database);
        await RunAsync(data, $"""
            CREATE ROLE {app} LOGIN PASSWORD 'made-up';
            GRANT USAGE ON SCHEMA home TO {app};
            GRANT ALL ON ALL TABLES IN SCHEMA home TO {app};
            ALTER TABLE home.parts DROP CONSTRAINT "PK_parts" CASCADE;
            DROP INDEX home."IX_people_subject", home."IX_people_name_key", home."IX_sign_ins_issuer_subject";
            {string.Concat(Tables.Select(t => $"""
                ALTER TABLE home.{t} ADD COLUMN IF NOT EXISTS household_id uuid;
                ALTER TABLE home.{t} ALTER COLUMN household_id SET DEFAULT nullif(current_setting('foyer.household', true), '')::uuid;
                ALTER TABLE home.{t} ENABLE ROW LEVEL SECURITY;
                CREATE POLICY home ON home.{t} USING (household_id = (SELECT nullif(current_setting('foyer.household', true), '')::uuid));
                """))}
            """);
        foreach (var (home, adult, zone) in new[] { (A, true, "Europe/Oslo"), (B, false, "Asia/Tokyo") })
        {
            await RunAsync(data, $"""
                SELECT set_config('foyer.household', '{home}', false);
                INSERT INTO home.parts (id, is_installed, is_on, adults_only, features, files) VALUES ('alpha', true, true, false, '{"{}"}', 'x'), ('beta', true, {(adult ? "true" : "false")}, false, '{"{}"}', 'x');
                WITH alex AS (INSERT INTO home.people (id, name, name_key, role, colour, subject, signed_in_as_adult, device_zone, created_at, updated_at)
                    VALUES (gen_random_uuid(), 'Alex', 'alex', {(adult ? 1 : 2)}, 1, 'one-account', {adult}, '{zone}', now(), now()) RETURNING id),
                signs AS (INSERT INTO home.sign_ins (id, person_id, issuer, subject, unconfirmed, linked_at) SELECT gen_random_uuid(), id, 'https://accounts.example/', 'one-account', {!adult}, now() FROM alex)
                INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'alpha', {adult}, now() FROM alex;
                """);
        }

        var modules = new ModuleSet([new Alpha(), new Beta()], new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Modules"] = "foyer,alpha,beta" }).Build());
        var said = new NpgsqlConnectionStringBuilder(database) { Username = app, Password = "made-up", MaxPoolSize = 2 }.ConnectionString;
        return (new ServiceCollection().AddSingleton(_ => ModuleDatabase.Pool(said)).AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema).AddSingleton(modules).AddSingleton<Assets>().AddSingleton<ISettings>(new Chosen())
            .AddSingleton<TimeProvider, Clock>().AddSingleton(sp => new HomeMemory(sp.GetRequiredService<TimeProvider>(), () => 1 << 20, () => TimeSpan.FromMinutes(15))).AddSingleton<PartsStore>().BuildServiceProvider(), data);
    }

    private static async Task RunAsync(NpgsqlDataSource data, string sql)
    {
        await using var run = data.CreateCommand(sql);
        await run.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task What_one_home_allows_is_nothing_in_the_other()
    {
        var (made, owner) = await MadeAsync();
        await using var _ = made;
        await using var __ = owner;
        var parts = made.GetRequiredService<PartsStore>();
        async Task Is(Guid home, string role, bool alpha, bool beta, string zone, bool unconfirmed)
        {
            using var here = CurrentHome.Be(home);
            var alex = Alex(role);
            Assert.Equal((alpha, beta), (await parts.StateAsync("alpha", alex, ct: Ct) != PartState.Hidden, await parts.IsOnAsync("beta", Ct)));
            Assert.Equal(alpha, (await parts.PermissionsAsync("alpha", alex, Ct)).Count > 0);
            Assert.Equal(zone, await parts.ZoneAsync("one-account", Ct));
            Assert.Equal(unconfirmed, await parts.IsUnconfirmedAsync(alex, Ct));
        }

        // Within the second that an answer is used again, and after it.
        for (var i = 0; i < 3; i++)
        {
            await Is(A, Roles.Adult, true, true, "Europe/Oslo", false);
            await Is(B, Roles.Child, false, false, "Asia/Tokyo", true);
            // Even were the token the same in both.
            await Is(B, Roles.Adult, false, false, "Asia/Tokyo", true);
            if (i == 1) ((Clock)made.GetRequiredService<TimeProvider>()).On(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public async Task At_once_each_gets_its_own_and_a_change_in_one_leaves_the_other()
    {
        var (made, owner) = await MadeAsync();
        await using var _ = made;
        await using var __ = owner;
        var parts = made.GetRequiredService<PartsStore>();
        await Parallel.ForAsync(0, 400, new ParallelOptions { CancellationToken = Ct, MaxDegreeOfParallelism = 16 }, async (i, ct) =>
        {
            using var here = CurrentHome.Be(i % 2 == 0 ? A : B);
            if (i % 7 == 0) parts.Forget();
            Assert.Equal(i % 2 == 0, await parts.IsOnAsync("beta", ct));
        });

        await RunAsync(owner, $"UPDATE home.parts SET is_on = NOT is_on WHERE id = 'beta'");
        using (CurrentHome.Be(A))
        {
            parts.Forget();
            Assert.False(await parts.IsOnAsync("beta", Ct));
        }

        using var b = CurrentHome.Be(B);
        // Its own second isn't over, and nobody has changed anything here in it.
        Assert.False(await parts.IsOnAsync("beta", Ct));
        parts.Forget();
        Assert.True(await parts.IsOnAsync("beta", Ct));
    }

    /// <summary>In a whole Foyer, a home nobody has asked about is read when something is asked for in it, by whoever asks. It's never told what's usual instead.</summary>
    [Fact]
    public async Task The_settings_of_a_home_that_isnt_here_are_read_when_theyre_asked_for()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await RunAsync(data, "INSERT INTO home.setting_values (setting, level, person_id, subject, value, locked, version) VALUES ('home.time_zone', 4, NULL, '', 'Europe/Oslo', false, 1000000); UPDATE home.settings_version SET version = 1000000");
        // What somebody chose for themselves, where a version before this looks for it too.
        using (var alex = await foyer.SignInAsync("alex")) { }
        await RunAsync(data, "UPDATE home.people SET time_zone = 'Asia/Tokyo'; INSERT INTO home.setting_values (setting, level, person_id, subject, value, locked, version) SELECT 'home.time_zone', 6, id, '', 'Asia/Tokyo', false, 1000000 FROM home.people");
        // The table hasn't the home in it yet, so what's in it is any home's. Each reads it for itself.
        using (CurrentHome.Be(B)) Assert.Equal("Europe/Oslo", foyer.Front.Services.GetRequiredService<ISettings>().Get(HomeSettings.TimeZone));
        // And changes nothing by that: where B has no people, it isn't that an older version took their choices back.
        await using var left = data.CreateCommand("SELECT count(*) FROM home.setting_values WHERE level = 6 AND value = 'Asia/Tokyo'");
        Assert.Equal(1L, await left.ExecuteScalarAsync(Ct));
    }
}
