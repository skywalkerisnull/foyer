using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Changing who's who is one at a time in a home, stops no other home, holds no connection, and runs out when whoever was at it has stopped.</summary>
public sealed class ChangingPeopleTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), Alex = Guid.NewGuid();

    private async Task<(ServiceProvider Services, NpgsqlDataSource Data)> MadeAsync()
    {
        var database = await services.NewDatabaseAsync();
        await using (var owner = new ServiceCollection().AddSingleton(_ => ModuleDatabase.Pool(database)).AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema).BuildServiceProvider())
        {
            await ModuleDatabase.MigrateAsync<HomeDbContext>(owner, Ct);
        }

        var data = NpgsqlDataSource.Create(database);
        await RunAsync(data, $"INSERT INTO home.households (id, name, created_at) VALUES ('{A}', 'A', now()), ('{B}', 'B', now())");
        await RunAsync(data, $"INSERT INTO home.parts (household_id, id, is_installed, is_on, adults_only, features, files) VALUES ('{B}', 'alpha', true, true, false, '{{}}', 'x')");
        await RunAsync(data, $"INSERT INTO home.people (household_id, id, name, name_key, role, colour, signed_in_as_adult, created_at, updated_at) VALUES ('{B}', '{Alex}', 'Alex', 'alex', 1, 1, true, now(), now())");
        var modules = new ModuleSet([new Alpha()], new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Modules"] = "foyer,alpha" }).Build());
        var two = new NpgsqlConnectionStringBuilder(database) { MaxPoolSize = 2, Timeout = 3 }.ConnectionString;
        return (new ServiceCollection().AddLogging().AddSingleton(_ => ModuleDatabase.Pool(two)).AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema).AddSingleton(modules).AddSingleton<Assets>().AddSingleton<ISettings>(new Chosen())
            .AddSingleton(TimeProvider.System).AddSingleton(new HomeMemory(TimeProvider.System, () => 1 << 20, () => TimeSpan.FromMinutes(15))).AddSingleton<PartsStore>().BuildServiceProvider(), data);
    }

    private static async Task<object?> RunAsync(NpgsqlDataSource data, string sql)
    {
        await using var run = data.CreateCommand(sql);
        return await run.ExecuteScalarAsync(Ct);
    }

    /// <summary>As each container has one of its own.</summary>
    private static ChangingPeople Container(IServiceProvider of, double seconds = 30, double wait = 5) => new(of.GetRequiredService<IServiceScopeFactory>(), NullLogger<ChangingPeople>.Instance) { Lasts = TimeSpan.FromSeconds(seconds), Wait = TimeSpan.FromSeconds(wait) };

    private static async Task<ChangingTurn> BeginAsync(ChangingPeople changing, Guid home)
    {
        using var _ = CurrentHome.Be(home);
        return await changing.BeginAsync(Ct);
    }

    private static async Task<bool> IsTakenAsync(ChangingPeople changing, Guid home)
    {
        using var _ = CurrentHome.Be(home);
        return await changing.IsTakenAsync(Ct);
    }

    private static async Task Is_busyAsync(ChangingPeople changing, Guid home) =>
        Assert.Equal(ChangingPeople.Busy, (await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => BeginAsync(changing, home))).Status.Detail);

    [Fact]
    public async Task One_that_hangs_in_one_home_stops_nothing_in_another_with_two_connections_for_all()
    {
        var (made, data) = await MadeAsync();
        await using var _ = made;
        await using var __ = data;
        var (one, other) = (Container(made), Container(made));
        // Somebody at it in A, for as long as this takes: a part doesn't answer.
        await using var hangs = await BeginAsync(one, A);
        await Is_busyAsync(other, A);
        Assert.True(await IsTakenAsync(other, A));
        Assert.False(await IsTakenAsync(other, B));

        using var here = CurrentHome.Be(B);
        await using (var turn = await other.BeginAsync(Ct))
        {
            await using var scope = made.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            // Somebody signs in, while whoever has B's turn asks something else.
            await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
            {
                await PersonDirectory.OneAtATimeAsync(db, Ct);
                Assert.Equal(1, await made.GetRequiredService<PartsStore>().AllAsync(Ct) is var parts ? parts.Count : 0);
                await turn.StillMineAsync(db, Ct);
                await transaction.CommitAsync(Ct);
            }

            // And who may open what.
            Assert.True(await made.GetRequiredService<PartsStore>().SetAsync("alpha", null, true, null, Alex, Ct, db => turn.StillMineAsync(db, Ct)));
        }

        Assert.False(await other.IsTakenAsync(Ct));
        Assert.True(await IsTakenAsync(other, A));
    }

    [Fact]
    public async Task One_whose_container_stopped_runs_out_and_another_begins()
    {
        var (made, data) = await MadeAsync();
        await using var _ = made;
        await using var __ = data;
        var changing = Container(made);
        // What a container leaves that stopped in the middle: nobody lets go of it, or makes it longer.
        await RunAsync(data, $"INSERT INTO home.changing_people (household_id, holder, until) VALUES ('{A}', gen_random_uuid(), now() + interval '8 seconds')");
        await Is_busyAsync(changing, A);
        await using var turn = await BeginAsync(changing, A);
        Assert.True(await IsTakenAsync(changing, A));
    }

    [Fact]
    public async Task It_lasts_as_long_as_the_work_and_whoever_lost_it_cant_finish()
    {
        var (made, data) = await MadeAsync();
        await using var _ = made;
        await using var __ = data;
        var changing = Container(made, seconds: 2);
        using var here = CurrentHome.Be(A);
        await using var scope = made.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        await using (var turn = await changing.BeginAsync(Ct))
        {
            await Task.Delay(TimeSpan.FromSeconds(3), Ct);
            Assert.True(await changing.IsTakenAsync(Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => turn.StillMineAsync(db, Ct));
            await using (var still = await db.Database.BeginTransactionAsync(Ct))
            {
                await turn.StillMineAsync(db, Ct);
                await still.CommitAsync(Ct);
            }

            // Held up for so long that another began.
            await RunAsync(data, "UPDATE home.changing_people SET holder = gen_random_uuid(), until = now() + interval '1 minute'");
            await using var late = await db.Database.BeginTransactionAsync(Ct);
            Assert.Equal(ChangingPeople.Busy, (await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => turn.StillMineAsync(db, Ct))).Status.Detail);
        }

        // Nor does it let go of the other's.
        Assert.True(await changing.IsTakenAsync(Ct));
    }

    [Fact]
    public async Task Of_many_at_once_one_has_it_at_a_time()
    {
        var (made, data) = await MadeAsync();
        await using var _ = made;
        await using var __ = data;
        var (there, most, done) = (0, 0, 0);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            await using var turn = await BeginAsync(Container(made, wait: 60), A);
            most = Math.Max(most, Interlocked.Increment(ref there));
            await Task.Delay(20, Ct);
            Interlocked.Decrement(ref there);
            Interlocked.Increment(ref done);
        }, Ct)));
        Assert.Equal((1, 8), (most, done));
    }
}
