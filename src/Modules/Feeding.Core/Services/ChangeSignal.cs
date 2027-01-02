using Foyer;
using Npgsql;

namespace Feeding.Services;

/// <summary>Something a program keeps in memory from the database, and must read again when another program changes it.</summary>
public interface IKeptInMemory
{
    /// <summary>Reads it again. If that fails, what's kept stays as it was.</summary>
    Task ReloadAsync(CancellationToken ct);
}

public interface IChangeSignal
{
    /// <summary>Tells the other programs on this database that something was saved. Call it after saving; it never throws.</summary>
    Task SendAsync();

    /// <summary>Another program saved something. What's kept in memory has already been read again.</summary>
    event Func<Task>? Received;
}

/// <summary>
/// Today's app and the Foyer module run side by side on one database. PostgreSQL's NOTIFY says "something changed" between them,
/// with nothing of what it was. <c>kept</c> is asked for late: what's kept may itself send this signal when it saves.
/// </summary>
public sealed class ChangeSignal(NpgsqlDataSource data, Func<IEnumerable<IKeptInMemory>> kept, ILogger<ChangeSignal> logger) : BackgroundService, IChangeSignal
{
    private const string Channel = "feeding_changed";
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);
    private readonly string me = Guid.NewGuid().ToString("N");
    private volatile bool listening;

    public event Func<Task>? Received;

    public bool IsListening => listening;

    public async Task SendAsync()
    {
        try
        {
            await using var command = data.CreateCommand("SELECT pg_notify($1, $2)");
            command.Parameters.Add(new() { Value = Channel });
            command.Parameters.Add(new() { Value = me });
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            logger.LogWarning(e, "Couldn't tell the other programs about a change. They'll see it at the next one.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                listening = false;
                logger.LogWarning(e, "Stopped hearing changes from other programs. Trying again in a second.");
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        // Kept for as long as Foyer runs, so it isn't one of the few that everything shares. What it hears is of any home.
        await using var connection = data.OutsideThePool();
        await connection.OpenAsync(ct);
        var heard = new Queue<string>();
        connection.Notification += (_, n) => heard.Enqueue(n.Payload);
        await using (var listen = new NpgsqlCommand($"LISTEN {Channel}", connection)) await listen.ExecuteNonQueryAsync(ct);
        // Whatever was said while nobody listened.
        await ReloadAsync(ct);
        listening = true;
        await AnnounceAsync();
        while (true)
        {
            if (heard.Count == 0 && !await connection.WaitAsync(Quiet, ct))
            {
                // A connection cut without a word looks the same as silence, so ask.
                await using var ask = new NpgsqlCommand("SELECT 1", connection);
                await ask.ExecuteNonQueryAsync(ct);
            }

            if (heard.Count == 0) continue;
            var others = heard.Any(from => from != me);
            heard.Clear();
            // Our own too: a reload that began before our save could otherwise have the last, older word.
            await ReloadAsync(ct);
            if (others) await AnnounceAsync();
        }
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        foreach (var one in kept()) await one.ReloadAsync(ct);
    }

    private async Task AnnounceAsync()
    {
        foreach (var handler in Received?.GetInvocationList().Cast<Func<Task>>() ?? [])
        {
            try
            {
                await handler();
            }
            catch (Exception e)
            {
                logger.LogError(e, "Something that follows changes failed.");
            }
        }
    }
}
