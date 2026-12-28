using Npgsql;
namespace Foyer.Host.Models;

/// <summary>How often each use has been asked for in a day.</summary>
internal interface IModelCount
{
    /// <summary>Takes one of the day's, if there is one.</summary>
    Task<bool> TakeAsync(string use, DateOnly day, int most, CancellationToken ct);
    Task GiveBackAsync(string use, DateOnly day);
    Task<int> UsedAsync(string use, DateOnly day, CancellationToken ct);
}

/// <summary>In <c>home.model_use</c>, so a restart gives nothing back. Days long past go with what else is old (<see cref="Assistants.AssistantStore.TidyAsync"/>).</summary>
internal sealed class CountInDatabase(NpgsqlDataSource data) : IModelCount
{
    // In one go, so several at once can't all be the last.
    public async Task<bool> TakeAsync(string use, DateOnly day, int most, CancellationToken ct)
    {
        await using var command = Command("INSERT INTO home.model_use AS u (use, day, asked) SELECT $1, $2, 1 WHERE $3 > 0 ON CONFLICT (use, day) DO UPDATE SET asked = u.asked + 1 WHERE u.asked < $3", use, day, most);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task GiveBackAsync(string use, DateOnly day)
    {
        await using var command = Command("UPDATE home.model_use SET asked = asked - 1 WHERE use = $1 AND day = $2 AND asked > 0", use, day);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<int> UsedAsync(string use, DateOnly day, CancellationToken ct)
    {
        await using var command = Command("SELECT asked FROM home.model_use WHERE use = $1 AND day = $2", use, day);
        return await command.ExecuteScalarAsync(ct) as int? ?? 0;
    }

    private NpgsqlCommand Command(string sql, params object[] with)
    {
        var command = data.CreateCommand(sql);
        foreach (var value in with) command.Parameters.Add(new() { Value = value });
        return command;
    }
}
