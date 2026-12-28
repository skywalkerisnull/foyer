using Foyer.Host.Parts;
using Npgsql;
using NpgsqlTypes;

namespace Foyer.Host.Home;

/// <summary>Foyer's own.</summary>
internal static class HomeSettings
{
    public const string AssistantsOn = "Assistants:On";

    /// <summary>The home's, and anyone's own. Ask <see cref="IZones"/>: someone who hasn't chosen goes by where their browser is.</summary>
    public static Setting<string> TimeZone { get; } =
        Setting.Zone("home.time_zone", "Home:TimeZone", "Time zone", "When a day starts here, and what time things are due.", "Australia/Brisbane") with { Lowest = SettingLevel.Person, Children = true, Guests = true };

    public static IReadOnlyList<Setting> All { get; } =
    [
        TimeZone,
        Setting.Flag("home.assistants", AssistantsOn, "Assistants", "Off, none can connect or do anything. What each was allowed is kept for when it's back on.", on: true),
        .. Lumen.LumenSettings.Ours,
    ];
}

/// <summary>What the household has chosen, over whatever the container was started with. Only settings a part declares, by the keys it gives.</summary>
internal sealed class LiveSettings : ConfigurationProvider, IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

    public void Apply(Dictionary<string, string?> chosen)
    {
        if (chosen.Count == Data.Count && chosen.All(c => Data.TryGetValue(c.Key, out var now) && now == c.Value)) return;
        Data = chosen;
        OnReload();
    }
}

/// <summary>What's kept of the home's own choice. <paramref name="Usual"/> is what holds while there's none; null while the part hasn't started with this version.</summary>
internal sealed record SettingRow(string? Value, string? Usual, string? ChangedBy, DateTimeOffset? ChangedAt);

/// <summary>What was chosen of a feature for one subject.</summary>
internal sealed record FeatureRow(bool On, string? ChangedBy, DateTimeOffset ChangedAt);

/// <summary>One change to make: what a level is to say, from what it says now.</summary>
internal sealed record SettingChange(string Setting, From At, Func<Said, Said> To, Guid? Person = null, string Subject = "")
{
    public static SettingChange Value(string setting, From at, string? value, Guid? person = null, string subject = "") => new(setting, at, s => s with { Value = value }, person, subject);
}

/// <summary>A change that isn't allowed, in words for whoever asked for it.</summary>
internal sealed class SettingRefusedException(string message) : Exception(message);

/// <summary>
/// Reads and writes <c>home.setting_values</c> (ADR-0019), and keeps <see cref="SettingsReader"/> in step with it, and this container's configuration for as long as code still reads that. Every change moves
/// <c>home.settings_version</c> in its own transaction: that one row is what every container looks at, and what makes writers take turns.
/// </summary>
internal sealed class HouseholdSettings(NpgsqlDataSource data, ModuleSet modules, IConfiguration configuration, LiveSettings live, SettingsReader reader, Models.ModelChoices models, TimeProvider clock)
{
    private const string Columns = "v.setting, v.level, v.person_id, v.subject, v.value, v.least, v.most, v.choices, v.locked";
    private readonly SemaphoreSlim turn = new(1, 1);
    private string people = "", choices = "";

    /// <summary>
    /// Begins: what the server's files say of the parts here is written down for the other containers, what an older version was told is taken up, and what's chosen is in memory before anything is answered.
    /// </summary>
    public async Task BeginAsync(CancellationToken ct)
    {
        await using (var connection = await data.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            var version = await NextAsync(connection, transaction, ct);
            var rows = await RowsAsync(connection, transaction, "true", [], ct);
            var now = new KeptSettings(rows, new Dictionary<string, Guid>());
            var moved = false;
            foreach (var setting in modules.Settings.Where(s => IsOurs(s.Part) && s.Setting.Key is not null).Select(s => s.Setting))
            {
                var said = reader.Files(setting.Id, KeptSettings.Nothing) ?? new();
                if (now.Says(setting.Id, From.Files) == said) continue;
                await KeepAsync(connection, transaction, new(setting.Id, From.Files, null, "", said), version, null, null, ct);
                moved = true;
            }

            foreach (var old in OldPlaces.Differences(await OldPlaces.ReadAsync(connection, transaction, ct), now, reader))
            {
                var before = now.Says(old.Setting, old.At, old.Person, old.Subject) ?? new();
                var row = new KeptSetting(old.Setting, old.At, old.Person, old.Subject, before with { Value = old.Value });
                await KeepAsync(connection, transaction, row, version, old.By, old.When, ct);
                await NoteAsync(connection, transaction, row, before.Value, old.By, old.When ?? clock.GetUtcNow(), ct);
                moved = true;
            }

            if (moved) await transaction.CommitAsync(ct);
        }

        await TakeUpAsync(ct);
        // Last, so that nothing given to the container is over it.
        ((IConfigurationBuilder)configuration).Add(live);
    }

    /// <summary>Takes up what has changed since last time, here or in another container. When nothing has, that's one short question.</summary>
    public async Task TakeUpAsync(CancellationToken ct)
    {
        await turn.WaitAsync(ct);
        try
        {
            // Of one moment, or a change between two questions would be missed for good.
            await using var connection = await data.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var (version, began, signIns, chosen) = (0L, Guid.Empty, "", "");
            await using (var command = new NpgsqlCommand("""
                SELECT version, began, (SELECT coalesce(md5(string_agg(id::text || subject, ',' ORDER BY id)), '') FROM home.people WHERE subject IS NOT NULL),
                    (SELECT coalesce(md5(string_agg(id || '=' || value, ',' ORDER BY id)), '') FROM home.settings WHERE starts_with(id, 'home.model:') OR starts_with(id, 'home.agreed:'))
                FROM home.settings_version
                """, connection, transaction))
            await using (var read = await command.ExecuteReaderAsync(ct))
            {
                if (await read.ReadAsync(ct)) (version, began, signIns, chosen) = (read.GetInt64(0), read.GetGuid(1), read.GetString(2), read.GetString(3));
            }

            var before = reader.Kept;
            if (chosen != choices)
            {
                // Looked at by itself, not by the version: an agreement taken back in a container of an older version counts here at once too.
                models.TakeUp(await ModelRowsAsync(connection, transaction, ct));
                choices = chosen;
            }

            var since = before.Since(began, version);
            if (since == version && signIns == people) return;
            var known = before.People;
            if (signIns != people)
            {
                var all = new Dictionary<string, Guid>(StringComparer.Ordinal);
                await using var command = new NpgsqlCommand("SELECT subject, id FROM home.people WHERE subject IS NOT NULL", connection, transaction);
                await using var read = await command.ExecuteReaderAsync(ct);
                while (await read.ReadAsync(ct)) all[read.GetString(0)] = read.GetGuid(1);
                known = all;
            }

            var changed = await RowsAsync(connection, transaction, since is null ? "true" : "v.version > $1", since is { } seen ? [seen] : [], ct);
            reader.TakeUp(since is null ? new(changed, known, version, began) : before.With(changed, known, version));
            people = signIns;
            live.Apply(InConfiguration());
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>
    /// The home's values by the keys code still reads. Always said, so that it reads just what the page shows, and not something the container was given that it can't be. What isn't known is left out: a
    /// part's own that hasn't started with this version.
    /// </summary>
    private Dictionary<string, string?> InConfiguration()
    {
        var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (part, setting) in modules.Settings)
        {
            if (setting.Key is not { } key) continue;
            var worked = reader.Work(setting, Whom.Home);
            if (IsOurs(part) || worked.Of > From.Followed || reader.Files(setting.Id) is not null) all[key] = setting.InConfiguration(worked.Value);
        }

        return all;
    }

    /// <summary>What's kept of the home's own, for the pages that show who changed it: with what's usual, once its part has started with this version.</summary>
    public async Task<IReadOnlyDictionary<string, SettingRow>> RowsAsync(CancellationToken ct)
    {
        // What another container has just kept, too, or a part that has just started would be said not to have.
        await TakeUpAsync(ct);
        var said = new Dictionary<string, SettingRow>(StringComparer.Ordinal);
        await using var command = data.CreateCommand("SELECT v.setting, v.value, p.name, v.changed_at FROM home.setting_values v LEFT JOIN home.people p ON p.id = v.changed_by WHERE v.level = $1");
        command.Parameters.Add(new() { Value = (short)From.Household });
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) said[read.GetString(0)] = new(read.IsDBNull(1) ? null : read.GetString(1), null, read.IsDBNull(2) ? null : read.GetString(2), read.IsDBNull(3) ? null : read.GetFieldValue<DateTimeOffset>(3));
        foreach (var setting in modules.Settings.Select(s => s.Setting))
        {
            if (reader.Files(setting.Id) is not null) said[setting.Id] = (said.GetValueOrDefault(setting.Id) ?? new(null, null, null, null)) with { Usual = UsualOf(setting) };
        }

        return said;
    }

    /// <summary>What it is while the home hasn't chosen.</summary>
    private string UsualOf(Setting setting) => reader.Work(setting, Whom.Platform).Value;

    public async Task<IReadOnlyDictionary<(string Feature, string Subject), FeatureRow>> FeatureRowsAsync(CancellationToken ct)
    {
        var rows = new Dictionary<(string, string), FeatureRow>();
        await using var command = data.CreateCommand("SELECT v.setting, v.subject, v.value = 'true', p.name, v.changed_at FROM home.setting_values v LEFT JOIN home.people p ON p.id = v.changed_by WHERE v.level = $1 AND v.value IS NOT NULL");
        command.Parameters.Add(new() { Value = (short)From.Subject });
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) rows[(read.GetString(0), read.GetString(1))] = new(read.GetBoolean(2), read.IsDBNull(3) ? null : read.GetString(3), read.IsDBNull(4) ? default : read.GetFieldValue<DateTimeOffset>(4));
        return rows;
    }

    /// <summary>Keeps what's chosen of a feature for one subject; null, and it follows the household again.</summary>
    public Task ChooseAsync(Feature feature, string subject, bool? on, Guid? by, CancellationToken ct) =>
        WriteAsync([SettingChange.Value(feature.Id, From.Subject, on is { } said ? said ? "true" : "false" : null, subject: subject)], by, ct);

    /// <summary>Keeps the home's choice. One that's what is usual isn't kept, nor is none (null), so the setting follows its part again.</summary>
    public Task ChooseAsync(Setting setting, string? value, Guid? by, CancellationToken ct) =>
        WriteAsync([SettingChange.Value(setting.Id, From.Household, value == UsualOf(setting) ? null : value)], by, ct);

    /// <summary>Everything chosen for a subject that's gone, features this version no longer has among them.</summary>
    public async Task ForgetAsync(string part, string subject, CancellationToken ct)
    {
        var gone = new List<SettingChange>();
        await using (var command = data.CreateCommand("SELECT setting FROM home.setting_values WHERE level = $1 AND subject = $2 AND starts_with(setting, $3)"))
        {
            foreach (var value in new object[] { (short)From.Subject, subject, part + "." }) command.Parameters.Add(new() { Value = value });
            await using var read = await command.ExecuteReaderAsync(ct);
            while (await read.ReadAsync(ct)) gone.Add(new(read.GetString(0), From.Subject, _ => new(), null, subject));
        }

        await WriteAsync(gone, null, ct);
    }

    /// <summary>
    /// Makes changes, all of them or none, writes each in the history, and takes them up here at once. Whether someone may is <see cref="SettingRules.MaySet"/>'s, asked before; whether it can be kept is looked at here,
    /// against what the levels above say now. One that changes nothing leaves nothing.
    /// </summary>
    /// <exception cref="SettingRefusedException">One can't be kept there.</exception>
    public async Task WriteAsync(IReadOnlyList<SettingChange> changes, Guid? by, CancellationToken ct)
    {
        if (changes.Count == 0) return;
        await using (var connection = await data.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            var (version, at) = (await NextAsync(connection, transaction, ct), clock.GetUtcNow());
            var changed = new List<KeptSetting>();
            foreach (var change in changes)
            {
                var levels = await RowsAsync(connection, transaction, "v.setting = $1 AND (v.person_id IS NULL OR v.person_id = $2) AND v.subject IN ('', $3)", [change.Setting, change.Person ?? Guid.Empty, change.Subject], ct);
                var before = levels.FirstOrDefault(r => r.At == change.At && r.Person == change.Person && r.Subject == change.Subject)?.Says ?? new();
                var after = change.To(before);
                if (after == before) continue;
                if (after.Value is { } value)
                {
                    if (reader.Find(change.Setting) is not { } setting) throw new SettingRefusedException("There's no such setting.");
                    var above = levels.Where(r => r.At < change.At).ToDictionary(r => r.At, r => r.Says);
                    if (reader.Files(setting.Id) is { } files) above[From.Files] = files;
                    above[change.At] = after;
                    if (SettingRules.Refusal(setting, change.At, value, above) is { } no) throw new SettingRefusedException(no);
                    after = after with { Value = setting.Read(value) };
                }

                var row = new KeptSetting(change.Setting, change.At, change.Person, change.Subject, after);
                await KeepAsync(connection, transaction, row, version, by, at, ct);
                await NoteAsync(connection, transaction, row, before.Value, by, at, ct);
                changed.Add(row);
            }

            if (changed.Count == 0) return;
            await OldPlaces.WriteAsync(connection, transaction, changed, reader, by, at, ct);
            await transaction.CommitAsync(ct);
        }

        await TakeUpAsync(ct);
    }

    /// <summary>Keeps or forgets rows that aren't settings: which model, and what's agreed to. All of them or none.</summary>
    public async Task KeepAsync(IReadOnlyList<(string Id, string? Value)> rows, Guid? by, CancellationToken ct)
    {
        await using (var connection = await data.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await NextAsync(connection, transaction, ct);
            foreach (var (id, value) in rows)
            {
                await using var command = new NpgsqlCommand(value is null ? "DELETE FROM home.settings WHERE id = $1"
                    : "INSERT INTO home.settings (id, value, changed_by, changed_at) VALUES ($1, $2, $3, $4) ON CONFLICT (id) DO UPDATE SET value = excluded.value, changed_by = excluded.changed_by, changed_at = excluded.changed_at", connection, transaction);
                command.Parameters.Add(new() { Value = id });
                if (value is not null)
                {
                    command.Parameters.Add(new() { Value = value });
                    command.Parameters.Add(Or(by, NpgsqlDbType.Uuid));
                    command.Parameters.Add(new() { Value = clock.GetUtcNow() });
                }

                await command.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        await TakeUpAsync(ct);
    }

    /// <summary>The next version. Its row is held until the transaction ends, so whoever sees a version sees everything up to it.</summary>
    private static async Task<long> NextAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("INSERT INTO home.settings_version (id, version, began) VALUES (1, 1, gen_random_uuid()) ON CONFLICT (id) DO UPDATE SET version = settings_version.version + 1 RETURNING version", connection, transaction);
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task<List<KeptSetting>> RowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string which, object[] with, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM home.setting_values v WHERE {which}", connection, transaction);
        foreach (var value in with) command.Parameters.Add(new() { Value = value });
        var rows = new List<KeptSetting>();
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct))
        {
            rows.Add(new(read.GetString(0), (From)read.GetInt16(1), read.IsDBNull(2) ? null : read.GetGuid(2), read.GetString(3),
                new(read.IsDBNull(4) ? null : read.GetString(4), read.IsDBNull(5) ? null : read.GetInt32(5), read.IsDBNull(6) ? null : read.GetInt32(6), read.IsDBNull(7) ? null : read.GetFieldValue<string[]>(7), read.GetBoolean(8))));
        }

        return rows;
    }

    private static async Task<IReadOnlyDictionary<string, string>> ModelRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand("SELECT id, value FROM home.settings WHERE value IS NOT NULL", connection, transaction);
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) if (Models.ModelChoices.IsOne(read.GetString(0))) rows[read.GetString(0)] = read.GetString(1);
        return rows;
    }

    private static async Task KeepAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, KeptSetting row, long version, Guid? by, DateTimeOffset? at, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO home.setting_values (setting, level, person_id, subject, value, least, most, choices, locked, version, changed_by, changed_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
            ON CONFLICT (setting, level, person_id, subject) DO UPDATE SET value = excluded.value, least = excluded.least, most = excluded.most, choices = excluded.choices, locked = excluded.locked,
                version = excluded.version, changed_by = excluded.changed_by, changed_at = excluded.changed_at
            """, connection, transaction);
        Says(command, row);
        command.Parameters.Add(new() { Value = version });
        command.Parameters.Add(Or(by, NpgsqlDbType.Uuid));
        command.Parameters.Add(Or(at, NpgsqlDbType.TimestampTz));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task NoteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, KeptSetting row, string? before, Guid? by, DateTimeOffset at, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("INSERT INTO home.setting_changes (setting, level, person_id, subject, value, least, most, choices, locked, value_before, changed_by, at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)", connection, transaction);
        Says(command, row);
        command.Parameters.Add(Or(before, NpgsqlDbType.Text));
        command.Parameters.Add(Or(by, NpgsqlDbType.Uuid));
        command.Parameters.Add(new() { Value = at });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void Says(NpgsqlCommand command, KeptSetting row)
    {
        command.Parameters.Add(new() { Value = row.Setting });
        command.Parameters.Add(new() { Value = (short)row.At });
        command.Parameters.Add(Or(row.Person, NpgsqlDbType.Uuid));
        command.Parameters.Add(new() { Value = row.Subject });
        command.Parameters.Add(Or(row.Says.Value, NpgsqlDbType.Text));
        command.Parameters.Add(Or(row.Says.Least, NpgsqlDbType.Integer));
        command.Parameters.Add(Or(row.Says.Most, NpgsqlDbType.Integer));
        command.Parameters.Add(Or(row.Says.Choices?.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Text));
        command.Parameters.Add(new() { Value = row.Says.Locked });
    }

    private static NpgsqlParameter Or(object? value, NpgsqlDbType type) => new() { Value = value ?? DBNull.Value, NpgsqlDbType = type };

    private bool IsOurs(string part) => IsOurs(modules, part);
    private static bool IsOurs(ModuleSet modules, string part) => part == ModuleSet.Home ? modules.IsFront : modules.Here.Any(m => m.Info.Id == part);

    /// <summary>
    /// What this container was started with, of the settings that are its parts'. What can't be read is as if it weren't there. <c>Foyer:Fixed</c> names those no page may change, commas between: each is named to the
    /// container that has its part.
    /// </summary>
    public static IReadOnlyDictionary<string, Said> InFiles(ModuleSet modules, IConfiguration configuration)
    {
        var settled = ServersOwn.Named(configuration, "Foyer:Fixed");
        return modules.Settings.Where(s => IsOurs(modules, s.Part) && s.Setting.Key is not null)
            .ToDictionary(s => s.Setting.Id, s => new Said(s.Setting.Read(configuration[s.Setting.Key!]), Locked: settled.Contains(s.Setting.Id, StringComparer.Ordinal)), StringComparer.Ordinal);
    }
}

/// <summary>Takes up what's been changed in another container. Without the database, what was last read holds.</summary>
internal sealed class SettingsWatch(HouseholdSettings settings, TimeProvider clock, ILogger<SettingsWatch> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(Every, clock);
        var failing = false;
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    await settings.TakeUpAsync(stopping);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    if (!failing) log.LogWarning(ex, "Couldn't read the household's settings. The last known hold.");
                    failing = true;
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }
}
