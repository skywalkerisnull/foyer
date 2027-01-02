using System.Collections.Concurrent;
using Foyer;
using Npgsql;

namespace Feeding.Services;

/// <summary>Something a program keeps in memory from the database, by home, and must read again when another program changes it.</summary>
public interface IKeptInMemory
{
    /// <summary>Reads the present home's again (<see cref="CurrentHome"/>), and leaves the others' alone. If that fails, what's kept stays as it was.</summary>
    Task ReloadAsync(CancellationToken ct);
}

public interface IChangeSignal
{
    /// <summary>Tells the other programs on this database that something was saved in this home. Call it after saving; it never throws.</summary>
    Task SendAsync();

    /// <summary>Another program saved something in the home this is raised in. What's kept of it in memory has already been read again.</summary>
    event Func<Task>? Received;

    /// <summary>This home's pages are open here: after a while of hearing nothing, it's told that it may have missed something.</summary>
    void Follow();
}

/// <summary>
/// Today's app and the Foyer module run side by side on one database. PostgreSQL's NOTIFY says "something changed" between them,
/// and in which home, with nothing of what it was. <c>kept</c> is asked for late: what's kept may itself send this signal when it saves.
/// </summary>
public sealed class ChangeSignal(NpgsqlDataSource data, Func<IEnumerable<IKeptInMemory>> kept, ILogger<ChangeSignal> logger) : BackgroundService, IChangeSignal
{
    private const string Channel = "feeding_changed";
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);
    private readonly string me = Guid.NewGuid().ToString("N");
    /// <summary>The homes something was saved, heard or looked at in here: those to read again once it listens again, as what was said meanwhile is lost.</summary>
    private readonly ConcurrentDictionary<Guid, bool> homes = new();
    private volatile bool listening;

    public event Func<Task>? Received;

    public bool IsListening => listening;

    public void Follow() => homes[CurrentHome.Id] = true;

    public async Task SendAsync()
    {
        if (CurrentHome.IdOrNone is not { } home)
        {
            logger.LogError("A change was told of without its home, so nobody was told.");
            return;
        }

        homes[home] = true;
        try
        {
            await using var command = data.CreateCommand("SELECT pg_notify($1, $2)");
            command.Parameters.Add(new() { Value = Channel });
            command.Parameters.Add(new() { Value = $"{me} {home:N}" });
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            logger.LogWarning(e, "Couldn't tell the other programs about a change. They'll see it at the next one.");
        }
    }

    /// <summary>Who said it and in which home. The version before says only who, and there's only the home this was started in then; null when there's none.</summary>
    internal static (string From, Guid? Home) Read(string said, Guid? startedIn) =>
        said.Split(' ') is [var from, var home] ? (from, Guid.TryParseExact(home, "N", out var id) ? id : null) : (said, startedIn);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Until nothing is started in a home any more (step 15 of docs/design/homes-apart.md).
        var startedIn = CurrentHome.IdOrNone;
        if (startedIn is { } one) homes[one] = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(startedIn, ct);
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

    private async Task ListenAsync(Guid? startedIn, CancellationToken ct)
    {
        // Kept for as long as Foyer runs, so it isn't one of the few that everything shares. What it hears is of any home, and says which.
        await using var connection = data.OutsideThePool();
        await connection.OpenAsync(ct);
        var heard = new Queue<string>();
        connection.Notification += (_, n) => heard.Enqueue(n.Payload);
        await using (var listen = new NpgsqlCommand($"LISTEN {Channel}", connection)) await listen.ExecuteNonQueryAsync(ct);
        // Whatever was said while nobody listened.
        var missed = homes.Keys.ToList();
        foreach (var home in missed) await ReloadAsync(home, ct);
        listening = true;
        foreach (var home in missed) await AnnounceAsync(home);
        while (true)
        {
            if (heard.Count == 0 && !await connection.WaitAsync(Quiet, ct))
            {
                // A connection cut without a word looks the same as silence, so ask.
                await using var ask = new NpgsqlCommand("SELECT 1", connection);
                await ask.ExecuteNonQueryAsync(ct);
            }

            if (heard.Count == 0) continue;
            var changed = heard.Select(said => Read(said, startedIn)).Where(said => said.Home is not null).ToLookup(said => said.Home!.Value, said => said.From);
            heard.Clear();
            foreach (var home in changed)
            {
                homes[home.Key] = true;
                // Our own too: a reload that began before our save could otherwise have the last, older word.
                await ReloadAsync(home.Key, ct);
                if (home.Any(from => from != me)) await AnnounceAsync(home.Key);
            }
        }
    }

    private async Task ReloadAsync(Guid home, CancellationToken ct)
    {
        using var its = CurrentHome.Be(home);
        foreach (var one in kept()) await one.ReloadAsync(ct);
    }

    private async Task AnnounceAsync(Guid home)
    {
        using var its = CurrentHome.Be(home);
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
