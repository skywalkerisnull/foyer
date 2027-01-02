using Foyer;
using Npgsql;

namespace Feeding.Services;

public interface IChangeSignal
{
    /// <summary>Tells the other containers on this database that something of this home's was saved. Call it after saving; it never throws.</summary>
    Task SendAsync();

    /// <summary>Another container saved something of this home's. Of any home's, when it isn't said whose: after nobody listened for a while, or from a version that had one home.</summary>
    event Func<Guid?, Task>? Received;
}

/// <summary>PostgreSQL's NOTIFY says between containers that something changed and in which home (ADR-0028), with nothing of what it was. One connection listens for all homes.</summary>
public sealed class ChangeSignal(NpgsqlDataSource data, ILogger<ChangeSignal> logger) : BackgroundService, IChangeSignal
{
    private const string Channel = "feeding_changed";
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);
    private readonly string me = Guid.NewGuid().ToString("N");
    private volatile bool listening;

    public event Func<Guid?, Task>? Received;

    public bool IsListening => listening;

    public async Task SendAsync()
    {
        try
        {
            await using var command = data.CreateCommand("SELECT pg_notify($1, $2)");
            command.Parameters.Add(new() { Value = Channel });
            command.Parameters.Add(new() { Value = Said(me, CurrentHome.IdOrNone) });
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            logger.LogWarning(e, "Couldn't tell the other containers about a change. They'll see it at the next one.");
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
                logger.LogWarning(e, "Stopped hearing changes from other containers. Trying again in a second.");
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
        await AnnounceAsync(null);
        listening = true;
        while (true)
        {
            if (heard.Count == 0 && !await connection.WaitAsync(Quiet, ct))
            {
                // A connection cut without a word looks the same as silence, so ask.
                await using var ask = new NpgsqlCommand("SELECT 1", connection);
                await ask.ExecuteNonQueryAsync(ct);
            }

            if (heard.Count == 0) continue;
            var others = heard.Select(Read).Where(h => h.From != me).Select(h => h.Home).ToHashSet();
            heard.Clear();
            // One that doesn't say whose is for every home, and then nobody needs telling twice.
            foreach (var home in others.Contains(null) ? [null] : others) await AnnounceAsync(home);
        }
    }

    /// <summary>A version that had one home says only who it is, and looks only at whether that's itself.</summary>
    internal static string Said(string from, Guid? home) => home is { } one ? $"{from}:{one:N}" : from;

    internal static (string From, Guid? Home) Read(string said) =>
        said.Split(':') is [var from, var home] && Guid.TryParseExact(home, "N", out var id) ? (from, id) : (said, null);

    private async Task AnnounceAsync(Guid? home)
    {
        foreach (var handler in Received?.GetInvocationList().Cast<Func<Guid?, Task>>() ?? [])
        {
            try
            {
                await handler(home);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Something that follows changes failed.");
            }
        }
    }
}
