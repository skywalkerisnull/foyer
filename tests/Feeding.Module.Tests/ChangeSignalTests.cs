using System.Security.Claims;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>Today's app and the module are two programs on one database. What one changes, the other must not go on denying.</summary>
public class ChangeSignalTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IHost> ProgramAsync(string database)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new());
        builder.Services.AddLogging();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        builder.Services.AddSingleton<IParts, AllOn>();
        builder.Services.AddSingleton<IFeatures, AllOn>();
        builder.Services.AddSingleton<ISettings>(new Foyer.Tests.Chosen());
        builder.Services.AddHttpContextAccessor();
        new FeedingModule().AddServices(builder.Services, new ConfigurationBuilder().AddInMemoryCollection([new("ConnectionStrings:foyer", database)]).Build());
        var host = builder.Build();
        using (WhoseRecords.Nobody()) await host.StartAsync(Ct);
        await UntilAsync(() => host.Services.GetRequiredService<ChangeSignal>().IsListening);
        return host;
    }

    /// <summary>Foyer's own part in this, which the host has.</summary>
    private sealed class AllOn : IParts, IFeatures
    {
        public Task<PartState> StateAsync(string id, ClaimsPrincipal user, string? feature = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> IsOnAsync(string id, CancellationToken ct = default) => Task.FromResult(true);
        public bool On(string feature) => true;
        public bool On(string feature, string subject) => true;
    }

    private static async Task UntilAsync(Func<bool> met, double seconds = 5)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!met())
        {
            Assert.True(DateTime.UtcNow < until, "It didn't happen in time.");
            await Task.Delay(25, Ct);
        }
    }

    private static async Task SleepAsync(IHost program, Func<SleepSessionService, Task> act)
    {
        await using var scope = program.Services.CreateAsyncScope();
        await act(scope.ServiceProvider.GetRequiredService<SleepSessionService>());
    }

    private static SleepStateSingleton Kept(IHost program) => program.Services.GetRequiredService<SleepStateSingleton>();

    [Fact]
    public async Task A_sleep_started_and_ended_in_one_program_shows_in_the_other()
    {
        using var whose = WhoseRecords.Of(1);
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        using var other = await ProgramAsync(database);

        await SleepAsync(one, s => s.StartSleepSessionAsync());
        await UntilAsync(() => Kept(other).IsCurrentlySleeping, 2);
        Assert.Equal(Kept(one).CurrentStartTimeUtc!.Value, Kept(other).CurrentStartTimeUtc!.Value, TimeSpan.FromMilliseconds(1));

        await SleepAsync(other, s => s.EndCurrentSleepSessionAsync());
        await UntilAsync(() => !Kept(one).IsCurrentlySleeping, 2);
    }

    /// <summary>What's kept in memory is read again out of any request, for every child at once.</summary>
    [Fact]
    public async Task Two_children_asleep_at_once_are_each_kept_as_they_are()
    {
        var database = await containers.NewDatabaseAsync();
        await using (var data = NpgsqlDataSource.Create(Containers.Plainly(database)))
        await using (var c = data.CreateCommand("""INSERT INTO "Babies" ("Name", "Sex", "Notes", "SortOrder", "PutAway", "CreatedAt", "IsDeleted") VALUES ('B', '', '', 1, false, now(), false), ('C', '', '', 2, false, now(), false)""")) await c.ExecuteNonQueryAsync(Ct);
        using var one = await ProgramAsync(database);
        using var other = await ProgramAsync(database);
        using (WhoseRecords.Of(1)) await SleepAsync(one, s => s.StartSleepSessionAsync(DateTime.UtcNow.AddMinutes(-50)));
        using (WhoseRecords.Of(2)) await SleepAsync(one, s => s.StartSleepSessionAsync(DateTime.UtcNow.AddMinutes(-20)));
        await UntilAsync(() => Since(1) is not null && Since(2) is not null);
        Assert.Equal(30, (Since(2)!.Value - Since(1)!.Value).TotalMinutes, 1.0);
        Assert.Null(Since(3));
        using (WhoseRecords.Of(1)) await SleepAsync(other, s => s.EndCurrentSleepSessionAsync());
        await UntilAsync(() => Since(1, one) is null);
        Assert.NotNull(Since(2, one));
        Assert.Throws<InvalidOperationException>(() => Kept(one).IsCurrentlySleeping);

        DateTime? Since(int baby, IHost? program = null)
        {
            using var whose = WhoseRecords.Of(baby);
            return Kept(program ?? other).CurrentStartTimeUtc;
        }
    }

    [Fact]
    public async Task Only_the_others_changes_are_announced()
    {
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        using var other = await ProgramAsync(database);
        int atOne = 0, atOther = 0;
        one.Services.GetRequiredService<ChangeSignal>().Received += () => { Interlocked.Increment(ref atOne); return Task.CompletedTask; };
        other.Services.GetRequiredService<ChangeSignal>().Received += () => { Interlocked.Increment(ref atOther); return Task.CompletedTask; };

        await one.Services.GetRequiredService<ChangeSignal>().SendAsync();
        await UntilAsync(() => Volatile.Read(ref atOther) == 1);
        await other.Services.GetRequiredService<ChangeSignal>().SendAsync();
        await UntilAsync(() => Volatile.Read(ref atOne) == 1);
        Assert.Equal((1, 1), (atOne, atOther));
    }

    [Fact]
    public async Task What_was_missed_while_cut_off_is_caught_up()
    {
        using var whose = WhoseRecords.Of(1);
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        await using var admin = NpgsqlDataSource.Create(Containers.Plainly(database));
        // Written by something that says nothing, then the listening connection is cut.
        await using (var c = admin.CreateCommand("""INSERT INTO "SleepSessions" ("BabyId", "StartTime", "CreatedAt", "IsDeleted") VALUES (1, now(), now(), false)""")) await c.ExecuteNonQueryAsync(Ct);
        Assert.False(Kept(one).IsCurrentlySleeping);
        await using (var c = admin.CreateCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND query ILIKE 'LISTEN%'")) Assert.Equal(1L, await c.ExecuteScalarAsync(Ct));
        await UntilAsync(() => Kept(one).IsCurrentlySleeping);
    }

    [Fact]
    public async Task A_signal_that_cant_be_sent_doesnt_fail_the_save()
    {
        await using var nowhere = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1");
        using var signal = new ChangeSignal(nowhere, () => [], Microsoft.Extensions.Logging.Abstractions.NullLogger<ChangeSignal>.Instance);
        await signal.SendAsync();
    }

    [Fact]
    public async Task Something_kept_in_memory_may_itself_tell_of_changes()
    {
        // As today's feature flags do: kept in memory, and saved through the live updates that send the signal.
        var services = new ServiceCollection().AddLogging().AddSingleton(NpgsqlDataSource.Create(await containers.NewDatabaseAsync())).AddChangeSignal();
        services.AddSingleton<IRealTimeService, ModuleChanges>().AddSingleton<Flags>().AddSingleton<IKeptInMemory>(sp => sp.GetRequiredService<Flags>());
        await using var program = services.BuildServiceProvider();
        await program.GetRequiredService<ChangeSignal>().StartAsync(Ct);
        await UntilAsync(() => program.GetRequiredService<Flags>().Reloads > 0);
    }

    /// <summary>What's saved in one home is told of in that home, and its pages and memory alone are brought up to date.</summary>
    [Fact]
    public async Task A_change_names_its_home_and_is_heard_in_that_one()
    {
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        using var other = await ProgramAsync(database);
        var theirs = Guid.NewGuid();
        var heard = new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        other.Services.GetRequiredService<ChangeSignal>().Received += () => { heard.Enqueue(CurrentHome.Id); return Task.CompletedTask; };
        var live = other.Services.GetRequiredService<Live>();
        var (ours, before) = (live.Version, "");
        using (CurrentHome.Be(theirs))
        {
            before = live.Version;
            await one.Services.GetRequiredService<ChangeSignal>().SendAsync();
        }

        await UntilAsync(() => !heard.IsEmpty);
        await one.Services.GetRequiredService<ChangeSignal>().SendAsync();
        await UntilAsync(() => heard.Count == 2);
        Assert.Equal([theirs, Containers.Home], heard);
        Assert.Equal(before, ours);
    }

    /// <summary>While a deploy is under way the version before may still say that something changed: there's only the one home then.</summary>
    [Fact]
    public async Task What_the_version_before_says_is_of_the_home_this_was_started_in()
    {
        var home = Guid.NewGuid();
        Assert.Equal(("them", Containers.Home), ChangeSignal.Read("them", Containers.Home));
        Assert.Equal(("them", home), ChangeSignal.Read($"them {home:N}", Containers.Home));
        // What can't be read is no home's, and nobody's told. It isn't taken for the one this was started in.
        Assert.Equal(("them", null), ChangeSignal.Read("them nonsense", Containers.Home));
        Assert.Equal(("them", null), ChangeSignal.Read("them", null));

        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        var heard = 0;
        one.Services.GetRequiredService<ChangeSignal>().Received += () => { Assert.Equal(Containers.Home, CurrentHome.Id); Interlocked.Increment(ref heard); return Task.CompletedTask; };
        await using var before = NpgsqlDataSource.Create(database);
        await using (var c = before.CreateCommand("SELECT pg_notify('feeding_changed', 'aabbccdd')")) await c.ExecuteNonQueryAsync(Ct);
        await UntilAsync(() => Volatile.Read(ref heard) == 1);
    }

    /// <summary>A child's number is no other child's, but what's read again is one home's, and has to leave the rest.</summary>
    [Fact]
    public async Task Reading_one_homes_sleeps_again_leaves_anothers_as_they_are()
    {
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        using var whose = WhoseRecords.Of(1);
        await SleepAsync(one, s => s.StartSleepSessionAsync());
        using (CurrentHome.Be(Guid.NewGuid()))
        {
            Assert.False(Kept(one).IsCurrentlySleeping);
            await Kept(one).ReloadAsync(Ct);
            Kept(one).SetSleeping();
        }

        Assert.True(Kept(one).IsCurrentlySleeping);
        Kept(one).SetAwake();
        await Kept(one).ReloadAsync(Ct);
        Assert.True(Kept(one).IsCurrentlySleeping);
    }

    private sealed class Flags(IRealTimeService changes) : IKeptInMemory
    {
        public int Reloads { get; private set; }
        public Task ReloadAsync(CancellationToken ct) { Assert.NotNull(changes); Reloads++; return Task.CompletedTask; }
    }
}
