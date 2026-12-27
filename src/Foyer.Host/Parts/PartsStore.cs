using System.Security.Claims;
using Foyer.Host.Infrastructure;
using Npgsql;

namespace Foyer.Host.Parts;

/// <summary>Reads and writes <c>home.parts</c>. One short query, kept for a second, answers every "is it there?" on a page.</summary>
public sealed class PartsStore(NpgsqlDataSource data, ModuleSet modules, Assets assets, TimeProvider clock) : IParts
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(1);
    /// <summary>How long the last answer does while the database doesn't.</summary>
    private static readonly TimeSpan MakeDo = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim turn = new(1, 1);
    private readonly Guid instance = Guid.NewGuid();
    private DateTimeOffset? started;
    // Kept by a clock that only goes forward.
    private (long At, IReadOnlyDictionary<string, PartStatus> Parts)? kept;
    private long? failed;

    public async Task<PartState> StateAsync(string id, ClaimsPrincipal user, string? feature = null, CancellationToken ct = default) =>
        PartRules.For((await AllAsync(ct)).GetValueOrDefault(id), user, clock.GetUtcNow(), feature);

    public async Task<bool> IsOnAsync(string id, CancellationToken ct = default) => (await AllAsync(ct)).GetValueOrDefault(id) is { On: true };

    /// <summary>Every installed part, whoever may open it.</summary>
    public async Task<IReadOnlyDictionary<string, PartStatus>> AllAsync(CancellationToken ct = default)
    {
        if (kept is { } k && clock.GetElapsedTime(k.At) < Keep) return k.Parts;
        await turn.WaitAsync(ct);
        try
        {
            if (kept is { } again && clock.GetElapsedTime(again.At) < Keep) return again.Parts;
            // Those who waited for one that failed don't each wait for their own.
            if (failed is { } f && clock.GetElapsedTime(f) < Keep) return LastKnown(null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            try
            {
                var parts = await ReadAsync(limit.Token);
                kept = (clock.GetTimestamp(), parts);
                failed = null;
                return parts;
            }
            catch (Exception ex) when (ex is NpgsqlException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                failed = clock.GetTimestamp();
                return LastKnown(ex);
            }
        }
        finally
        {
            turn.Release();
        }
    }

    private IReadOnlyDictionary<string, PartStatus> LastKnown(Exception? why) =>
        kept is { } k && clock.GetElapsedTime(k.At) < MakeDo ? k.Parts : throw new PartsUnknownException(why);

    private async Task<IReadOnlyDictionary<string, PartStatus>> ReadAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var parts = new Dictionary<string, PartStatus>();
        // How long ago, by the database's clock: containers' own may differ.
        await using var command = data.CreateCommand("SELECT id, is_on, adults_only, features, extract(epoch FROM now() - seen_at)::float8, files FROM home.parts WHERE is_installed");
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            parts[rows.GetString(0)] = new PartStatus(rows.GetString(0), rows.GetBoolean(1), rows.GetBoolean(2),
                rows.IsDBNull(4) ? null : now - TimeSpan.FromSeconds(rows.GetDouble(4)), rows.GetFieldValue<string[]>(3).ToHashSet(), rows.GetString(5));
        }

        return parts;
    }

    /// <summary>The front says which parts there are. Those no longer in its settings keep their row and their data.</summary>
    public async Task InstallAsync(CancellationToken ct)
    {
        foreach (var part in modules.Known.Where(m => modules.IsInstalled(m.Id)))
        {
            await RunAsync("INSERT INTO home.parts (id, adults_only) VALUES ($1, $2) ON CONFLICT (id) DO UPDATE SET is_installed = true", ct, part.Id, part.AdultsOnly);
        }

        await RunAsync("UPDATE home.parts SET is_installed = false WHERE NOT id = ANY($1)", ct, (object)modules.Known.Select(m => m.Id).Where(modules.IsInstalled).ToArray());
    }

    /// <summary>The parts running here are running. While an older container finishes, the newer one's word stands.</summary>
    public async Task BeatAsync(CancellationToken ct)
    {
        if (started is null)
        {
            await using var command = data.CreateCommand("SELECT now()");
            started = new DateTimeOffset((DateTime)(await command.ExecuteScalarAsync(ct))!);
        }

        foreach (var part in modules.Here.Select(m => m.Info))
        {
            await RunAsync("""
                INSERT INTO home.parts AS p (id, adults_only, features, instance, started_at, files, seen_at) VALUES ($1, $2, $3, $4, $5, $6, now())
                ON CONFLICT (id) DO UPDATE SET features = excluded.features, instance = excluded.instance, started_at = excluded.started_at, files = excluded.files, seen_at = excluded.seen_at
                WHERE p.instance IS NULL OR p.instance = excluded.instance OR p.started_at <= excluded.started_at OR p.seen_at < now() - interval '15 seconds'
                """, ct, part.Id, part.AdultsOnly, part.Features.ToArray(), instance, started, assets.PartHash(part));
        }
    }

    /// <summary>They're stopping: say so now rather than leave others to notice.</summary>
    public Task StopAsync(CancellationToken ct) => RunAsync("UPDATE home.parts SET instance = NULL, seen_at = NULL WHERE instance = $1", ct, instance);

    /// <summary>An adult's choice; null leaves that as it is. False when there's no such part.</summary>
    public async Task<bool> SetAsync(string id, bool? on, bool? adultsOnly, CancellationToken ct)
    {
        var changed = await RunAsync("UPDATE home.parts SET is_on = coalesce($2::boolean, is_on), adults_only = coalesce($3::boolean, adults_only) WHERE id = $1 AND is_installed", ct, id, on, adultsOnly);
        kept = null;
        return changed > 0;
    }

    private async Task<int> RunAsync(string sql, CancellationToken ct, params object?[] values)
    {
        await using var command = data.CreateCommand(sql);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>The database hasn't said which parts there are for a while. Nothing is shown on a guess.</summary>
public sealed class PartsUnknownException(Exception? why) : Exception("The database didn't answer.", why);

/// <summary>Says every few seconds that the parts here are running, and says so when they stop.</summary>
internal sealed class Heartbeat(PartsStore parts, TimeProvider clock, ILogger<Heartbeat> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(PartRules.Beat, clock);
        do
        {
            try
            {
                await parts.BeatAsync(stopping);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Couldn't record that these parts are running. Trying again shortly.");
            }
        }
        while (await timer.WaitForNextTickAsync(stopping));
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        try
        {
            await parts.StopAsync(ct);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Couldn't record that these parts have stopped. Others will notice within {Silence}.", PartRules.Silence);
        }
    }
}
