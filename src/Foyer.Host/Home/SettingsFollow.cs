using Foyer.Host.Data;
using Foyer.Host.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>What one person had chosen, and what was chosen for them as one of a part's children, when it becomes another's.</summary>
internal static class SettingsFollow
{
    /// <summary>
    /// What's to be kept: the second takes what they hadn't chosen themselves, and nothing is left with the first. Where both chose, the second's holds; those are the clashes, with what the first had
    /// chosen. The home's own choices aren't touched, nor is what a part keeps by an id of its own, which a child has still.
    /// </summary>
    public static (IReadOnlyList<KeptSetting> Rows, IReadOnlyList<(KeptSetting Kept, string? Lost)> Clashes) Between(IReadOnlyCollection<KeptSetting> kept, Guid from, Guid to)
    {
        var (rows, clashes) = (new List<KeptSetting>(), new List<(KeptSetting, string?)>());
        foreach (var row in kept.Where(r => !r.Says.IsNothing))
        {
            KeptSetting? theirs = row.At switch
            {
                From.Person when row.Person == from => row with { Person = to },
                From.Subject when row.Subject == from.ToString() => row with { Subject = to.ToString() },
                _ => null,
            };
            if (theirs is null) continue;
            var own = kept.FirstOrDefault(r => r.Key == theirs.Key && !r.Says.IsNothing);
            if (own is null) rows.Add(theirs);
            else if (own.Says != row.Says) clashes.Add((own, row.Says.Value));
            rows.Add(row with { Says = new(), SaidOn = null });
        }

        return (rows, clashes);
    }
}

internal sealed partial class HouseholdSettings
{
    /// <summary>
    /// Takes the settings' turn in a caller's own transaction, before it locks anybody's row: whoever changes a setting takes this first and the person after, so the other way round each could wait for the
    /// other. What an older version was told is taken up, as before any change.
    /// </summary>
    /// <returns>The version its changes have.</returns>
    public async Task<long> HoldAsync(HomeDbContext db, CancellationToken ct)
    {
        var (connection, transaction) = Of(db);
        var version = await NextAsync(connection, transaction, ct);
        await TakeUpOldAsync(connection, transaction, new(await RowsAsync(connection, transaction, "true", [], ct), new Dictionary<string, Guid>()), version, ct);
        return version;
    }

    /// <summary>Makes one person's choices, and what was chosen for them, another's, with their history (<see cref="SettingsFollow"/>). Say <see cref="FollowedAsync"/> once it's saved.</summary>
    /// <param name="version">From <see cref="HoldAsync"/>, in the same transaction.</param>
    /// <param name="same">The first is about to go, being the second: what they changed for others was changed by the second.</param>
    /// <param name="by">Who says so.</param>
    public async Task FollowAsync(HomeDbContext db, long version, Guid from, Guid to, bool same, Guid by, CancellationToken ct)
    {
        var (connection, transaction) = Of(db);
        var at = clock.GetUtcNow();
        object[] both = [new[] { from, to }, new[] { from.ToString(), to.ToString() }];
        // Only what a part looks after has a subject.
        const string Theirs = "(v.person_id = ANY($1) OR v.subject = ANY($2))";
        var said = await SaidByAsync(connection, transaction, from, ct);
        var (rows, clashes) = SettingsFollow.Between(await RowsAsync(connection, transaction, Theirs, both, ct), from, to);
        foreach (var row in rows)
        {
            // It was said when it was said, by whom it was.
            var (who, when) = row.Says.IsNothing ? (by, at) : said[(row.Setting, row.At)];
            await KeepAsync(connection, transaction, row, version, who == from ? to : who, when, ct);
        }

        await RunAsync("UPDATE home.setting_changes SET person_id = $2 WHERE person_id = $1", from, to);
        await RunAsync("UPDATE home.setting_changes SET subject = $2 WHERE subject = $1", from.ToString(), to.ToString());
        // The history has both now, so it ends with what holds.
        foreach (var (kept, lost) in clashes) await NoteAsync(connection, transaction, kept, lost, by, at, ct);
        if (same)
        {
            foreach (var table in new[] { "setting_values", "setting_changes", "settings", "feature_choices" }) await RunAsync($"UPDATE home.{table} SET changed_by = $2 WHERE changed_by = $1", from, to);
        }
        else
        {
            await RunAsync("UPDATE home.setting_changes SET changed_by = $2 WHERE person_id = $2 AND changed_by = $1", from, to);
        }

        await OldPlaces.WriteAsync(connection, transaction, rows, reader, version, by, at, ct);

        async Task RunAsync(string sql, params object[] with)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var value in with) command.Parameters.Add(new() { Value = value });
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>What someone was to be told of is private to whoever chose it: none is left as somebody else takes the place.</summary>
    /// <param name="version">From <see cref="HoldAsync"/>, in the same transaction.</param>
    public async Task ForgetNoticesOfAsync(HomeDbContext db, long version, Guid person, CancellationToken ct)
    {
        var (connection, transaction) = Of(db);
        var at = clock.GetUtcNow();
        var gone = (await RowsAsync(connection, transaction, "v.level = $1 AND v.person_id = $2", [(short)From.Person, person], ct))
            .Where(r => NotificationSettings.KindOf(r.Setting) is not null).Select(r => r with { Says = new(), SaidOn = null }).ToList();
        foreach (var row in gone) await KeepAsync(connection, transaction, row, version, null, at, ct);
        await OldPlaces.WriteAsync(connection, transaction, gone, reader, version, null, at, ct);
    }

    /// <summary>It's saved: in use here at once, and in the other containers in a moment.</summary>
    public Task FollowedAsync() => AfterwardsAsync([]);

    /// <summary>Who said what's kept of one person, and when.</summary>
    private static async Task<Dictionary<(string, From), (Guid?, DateTimeOffset?)>> SaidByAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid person, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT setting, level, changed_by, changed_at FROM home.setting_values WHERE person_id = $1 OR subject = $2", connection, transaction);
        command.Parameters.Add(new() { Value = person });
        command.Parameters.Add(new() { Value = person.ToString() });
        var said = new Dictionary<(string, From), (Guid?, DateTimeOffset?)>();
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) said[(read.GetString(0), (From)read.GetInt16(1))] = (read.IsDBNull(2) ? null : read.GetGuid(2), read.IsDBNull(3) ? null : read.GetFieldValue<DateTimeOffset>(3));
        return said;
    }

    private static (NpgsqlConnection, NpgsqlTransaction) Of(HomeDbContext db) => ((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction());
}
