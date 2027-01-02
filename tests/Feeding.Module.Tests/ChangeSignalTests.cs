using System.Collections.Concurrent;
using System.Security.Claims;
using Feeding.Services;
using Foyer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>Two containers on one database. What one changes, the other tells its open pages, and only those of the home it's in (ADR-0028).</summary>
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
        using (Feeding.Data.WhoseRecords.Nobody()) await host.StartAsync(Ct);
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

    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    /// <summary>What a container hears of the others, one home after another.</summary>
    private static ConcurrentQueue<Guid?> Hears(IHost program)
    {
        var heard = new ConcurrentQueue<Guid?>();
        program.Services.GetRequiredService<ChangeSignal>().Received += home => { heard.Enqueue(home); return Task.CompletedTask; };
        return heard;
    }

    private static async Task SayAsync(IHost program, Guid home)
    {
        using var _ = CurrentHome.Be(home);
        await program.Services.GetRequiredService<ChangeSignal>().SendAsync();
    }

    [Fact]
    public async Task What_changes_says_in_which_home()
    {
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        using var other = await ProgramAsync(database);
        var heard = Hears(other);
        await SayAsync(one, A);
        await UntilAsync(() => heard.Count == 1);
        await SayAsync(one, B);
        await UntilAsync(() => heard.Count == 2);
        Assert.Equal([A, B], heard);

        // The version before says only who it is, and had one home: it may be any here.
        await using var before = NpgsqlDataSource.Create(Containers.Plainly(database));
        await using (var say = before.CreateCommand("SELECT pg_notify('feeding_changed', '0123456789abcdef0123456789abcdef')")) await say.ExecuteNonQueryAsync(Ct);
        await UntilAsync(() => heard.Count == 3);
        Assert.Equal([A, B, null], heard);
    }

    [Fact]
    public async Task Only_the_others_changes_are_announced()
    {
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        using var other = await ProgramAsync(database);
        var (atOne, atOther) = (Hears(one), Hears(other));
        await SayAsync(one, A);
        await UntilAsync(() => atOther.Count == 1);
        await SayAsync(other, A);
        await UntilAsync(() => atOne.Count == 1);
        Assert.Equal((1, 1), (atOne.Count, atOther.Count));
    }

    [Fact]
    public async Task What_was_missed_while_cut_off_may_be_any_homes()
    {
        var database = await containers.NewDatabaseAsync();
        using var one = await ProgramAsync(database);
        var heard = Hears(one);
        await using var admin = NpgsqlDataSource.Create(Containers.Plainly(database));
        await using (var c = admin.CreateCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND query ILIKE 'LISTEN%'")) Assert.Equal(1L, await c.ExecuteScalarAsync(Ct));
        await UntilAsync(() => !heard.IsEmpty);
        Assert.Equal([null], heard);
    }

    [Fact]
    public async Task A_signal_that_cant_be_sent_doesnt_fail_the_save()
    {
        await using var nowhere = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1");
        using var signal = new ChangeSignal(nowhere, Microsoft.Extensions.Logging.Abstractions.NullLogger<ChangeSignal>.Instance);
        await signal.SendAsync();
    }
}
