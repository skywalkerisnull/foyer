using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer;

/// <summary>
/// PostgreSQL's NOTIFY says between containers that something changed and in which home (ADR-0028): which kind of thing at most, and nothing of what it was. One connection listens for all homes. It goes by the database, as Foyer
/// always has one, and not by Valkey, which it may not.
/// </summary>
/// <param name="channel">Whose news it is. Written in the code, never from outside.</param>
public abstract class ContainersSignal(NpgsqlDataSource data, string channel, ILogger logger) : BackgroundService
{
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);
    private readonly string me = Guid.NewGuid().ToString("N");
    private volatile bool listening;

    public bool IsListening => listening;

    /// <summary>
    /// Another container said so. Of any home, when it isn't said whose: after nobody listened for a while, or from a version that had one home. Then anything may have changed, unless it says what: that's the
    /// installation's own.
    /// </summary>
    /// <param name="what">Which kind of thing, or empty.</param>
    protected abstract Task HeardAsync(Guid? home, string what);

    /// <summary>Tells the others that something of this home's changed. Call it after saving; it never throws.</summary>
    protected Task SayAsync(string what = "") => SayAsync(CurrentHome.IdOrNone, what);

    protected async Task SayAsync(Guid? home, string what)
    {
        try
        {
            await using var command = data.CreateCommand("SELECT pg_notify($1, $2)");
            command.Parameters.Add(new() { Value = channel });
            command.Parameters.Add(new() { Value = Said(me, home, what) });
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
        await using (var listen = new NpgsqlCommand($"LISTEN {channel}", connection)) await listen.ExecuteNonQueryAsync(ct);
        // Whatever was said while nobody listened.
        await TellAsync(null, "");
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
            var others = heard.Select(Read).Where(h => h.From != me).Select(h => (h.Home, h.What)).ToHashSet();
            heard.Clear();
            // One that doesn't say whose is for every home, and then nobody needs telling twice.
            if (others.Any(o => o.Home is null && o.What.Length == 0)) await TellAsync(null, "");
            else foreach (var (home, what) in others) await TellAsync(home, what);
        }
    }

    /// <summary>A version that had one home says only who it is, and looks only at whether that's itself.</summary>
    public static string Said(string from, Guid? home, string what = "") => home is not { } one ? what.Length == 0 ? from : $"{from}::{what}" : what.Length == 0 ? $"{from}:{one:N}" : $"{from}:{one:N}:{what}";

    public static (string From, Guid? Home, string What) Read(string said) =>
        said.Split(':') is [var who, "", var installations] ? (who, null, installations) : said.Split(':') is [var from, var home, .. var rest] && Guid.TryParseExact(home, "N", out var id) ? (from, id, rest is [var what] ? what : "") : (said, null, "");

    private async Task TellAsync(Guid? home, string what)
    {
        try
        {
            await HeardAsync(home, what);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Something that follows changes failed.");
        }
    }
}
